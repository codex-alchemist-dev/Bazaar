#!/usr/bin/env bash
# PostgreSQL 18 to 19 upgrade drill on a clean managed Linux install (doc 33 "Upgrading to PostgreSQL 19" [PROPOSED]; doc 42 section 6 Q6; runbook docs/runbooks/pg-upgrade-drill.md).
# This is the release gate for the major upgrade path: it installs a clean managed instance on PostgreSQL 18 with both bundles linked, writes real state (a chat
# message, a board card, a Vault note, a pgvector probe with an HNSW index), runs `db upgrade --to 19` through the host's own command (verified
# pg_dump restore point, `pg_upgrade --check`, copy-mode `pg_upgrade`), proves the PostgreSQL 18 directory is untouched, then rolls back with `db rollback`, starts the host on 19, checks every
# piece of state against the fingerprint taken before, restarts the host twice, and takes the first `db backup` on 19 (doc 33 step 5: the first backup on 19 verifies).
# Exit 0 = every check passed; non-zero = the first failed step (the log says which). Linux only: the Windows 19 bundle is not published yet (docs/FORWARD-FACING.md).
#
#   sudo scripts/drill/pg-upgrade-drill.sh [--prefix DIR] [--log FILE] [--skip-install] [--skip-prereqs] [--work DIR]
#
# --skip-install reuses an install made earlier with install-linux.sh --development --keep-running --extra-pg-major 19 at the same prefix (PostgreSQL 18 running the host).
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PREFIX="${BAZAAR_INSTALL_PREFIX:-/opt/bazaar}"
LOG="${BAZAAR_DRILL_LOG:-$ROOT/pg-upgrade-drill-$(date -u +%Y%m%dT%H%M%SZ).log}"
WORK=""; SKIP_INSTALL=0; SKIP_PREREQS=0
while [ $# -gt 0 ]; do
  case "$1" in
    --prefix) PREFIX="$2"; shift 2 ;;
    --log) LOG="$2"; shift 2 ;;
    --work) WORK="$2"; shift 2 ;;
    --skip-install) SKIP_INSTALL=1; shift ;;
    --skip-prereqs) SKIP_PREREQS=1; shift ;;
    *) echo "unknown option: $1" >&2; exit 64 ;;
  esac
done
[ "$(id -u)" -eq 0 ] || { echo "run as root (sudo)." >&2; exit 64; }

DATA_ROOT="$PREFIX/data"; APP_DIR="$PREFIX/app"; BOOT_ROOT="$PREFIX/boot"; BUNDLE_ROOT="$PREFIX/pg"
STATUS_PORT="${BAZAAR_STATUS_PORT:-7390}"; STATUS="http://127.0.0.1:$STATUS_PORT"
DB_PORT="${BAZAAR_DB_PORT:-54320}"; SVC_USER=bazaar; OLD_MAJOR=18; NEW_MAJOR=19
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"; export PATH="$DOTNET_ROOT:$PATH"
WORK="${WORK:-$(mktemp -d /tmp/bazaar-pgupgrade.XXXXXX)}"; BUNDLE="$WORK/bundle"; HOST_LOG="$PREFIX/host.log"
mkdir -p "$(dirname "$LOG")" "$WORK"; : > "$LOG"
log() { printf '%s %s\n' "$(date -u +%FT%TZ)" "$*" | tee -a "$LOG"; }
STEP=0; step() { STEP=$((STEP+1)); STEP_NAME="$1"; log "=== step $STEP: $1"; }
ok() { log "--- ok: $STEP_NAME"; }
die() { log "!!! FAILED at step $STEP ($STEP_NAME): $*"; log "log: $LOG"; exit 1; }

# The PostgreSQL major the host is configured for; the drill flips it after the upgrade, as the operator does ("Set Bazaar:Database:Major to 19").
CUR_MAJOR=$OLD_MAJOR
host_env() {
  printf '%s\n' \
    "HOME=$PREFIX" "DOTNET_ROOT=$DOTNET_ROOT" "PATH=$DOTNET_ROOT:$PATH" "DOTNET_CLI_HOME=$PREFIX/dotnet-home" "DOTNET_CLI_TELEMETRY_OPTOUT=1" "DOTNET_NOLOGO=1" \
    "Bazaar__Host__BootRoot=$BOOT_ROOT" "Bazaar__Host__DataRoot=$DATA_ROOT" \
    "Bazaar__Database__Mode=Managed" "Bazaar__Database__Major=$CUR_MAJOR" "Bazaar__Database__BundleRoot=$BUNDLE_ROOT" "Bazaar__Database__DataRoot=$DATA_ROOT" "Bazaar__Database__Port=$DB_PORT" \
    "Bazaar__Http__BlobRoot=$DATA_ROOT/blobs" "DOTNET_ENVIRONMENT=Development" \
    "Bazaar__Host__DataVolume__DevOptOut=true" "Bazaar__SealedVault__MountRootAttested=true" "Bazaar__SealedGit__TempRoot=$DATA_ROOT/vault-mount/tmp" \
    "Bazaar__Ops__DataDirectory=$DATA_ROOT/ops" "Bazaar__Kodo__DataDirectory=$DATA_ROOT/kodo"
}
as_svc() { local e; mapfile -t e < <(host_env); runuser -u "$SVC_USER" -- env "${e[@]}" "$@"; }
host() { as_svc dotnet "$APP_DIR/Bazaar.Server.Host.dll" "$@"; }

stop_host() {
  local pid; pid="$(pgrep -u "$SVC_USER" -f 'Bazaar.Server.Host.dll' | head -1)"
  [ -z "$pid" ] && return 0
  kill "$pid" 2>/dev/null
  for _ in $(seq 1 60); do kill -0 "$pid" 2>/dev/null || break; sleep 1; done
  kill -0 "$pid" 2>/dev/null && { kill -9 "$pid" 2>/dev/null; sleep 1; }
  for _ in $(seq 1 30); do pgrep -u "$SVC_USER" -x postgres >/dev/null || break; sleep 1; done
}
start_host() {
  local e; mapfile -t e < <(host_env)
  : > "$HOST_LOG"; chown "$SVC_USER:$SVC_USER" "$HOST_LOG"
  ( cd "$APP_DIR"; nohup runuser -u "$SVC_USER" -- env "${e[@]}" dotnet Bazaar.Server.Host.dll --Bazaar:Host:Status:Port="$STATUS_PORT" >"$HOST_LOG" 2>&1 & )
  local i
  for i in $(seq 1 180); do
    [ "$(curl -sS -m 3 -o /dev/null -w '%{http_code}' "$STATUS/health/ready" 2>/dev/null)" = "200" ] && { log "host ready after ~${i}s"; return 0; }
    pgrep -u "$SVC_USER" -f 'Bazaar.Server.Host.dll' >/dev/null || { log "host exited:"; tail -n 30 "$HOST_LOG" | tee -a "$LOG"; return 1; }
    sleep 1
  done
  tail -n 30 "$HOST_LOG" | tee -a "$LOG"; return 1
}
# One cluster of a given major opened with a throwaway trust file and a private socket, so the drill can read and write rows without the sealed superuser
# password. The host must be stopped. The cluster's own pg_hba.conf is not touched.
TRUST_HBA="$WORK/trust_hba.conf"; SOCK="$WORK/sock"
pg_open() { # major
  local m="$1"; mkdir -p "$SOCK"; chown "$SVC_USER" "$SOCK" "$WORK"; printf 'local all all trust\nhost all all 127.0.0.1/32 trust\n' > "$TRUST_HBA"; chmod 644 "$TRUST_HBA"
  PGBIN="$BUNDLE_ROOT/$m/bin"; OPEN_MAJOR="$m"
  runuser -u "$SVC_USER" -- "$PGBIN/pg_ctl" -D "$DATA_ROOT/pg/$m/data" -o "-p $DB_PORT -h 127.0.0.1 -c unix_socket_directories=$SOCK -c hba_file=$TRUST_HBA" -l "$WORK/pg$m.log" -w start >/dev/null
}
pg_close() { runuser -u "$SVC_USER" -- "$PGBIN/pg_ctl" -D "$DATA_ROOT/pg/$OPEN_MAJOR/data" -m fast -w stop >/dev/null; }
sql() { "$PGBIN/psql" -h 127.0.0.1 -p "$DB_PORT" -U bazaar_admin postgres -v ON_ERROR_STOP=1 -Atq "$@"; }
# The Vault is always sealed (doc 61): at rest it is ciphertext under $DATA_ROOT/sealed, and the plaintext mount exists only while the host runs.
# The drill therefore fingerprints the sealed files (names and bytes) and checks that no plaintext Vault is left on disk.
vault_sealed_sha() { (cd "$DATA_ROOT/sealed" && find . -type f ! -name scope.lock ! -name scope.lease | sort | xargs -r sha256sum | sha256sum | cut -d' ' -f1); }
vault_plain_left() { [ -d "$DATA_ROOT/vault-mount/vault" ] && [ -n "$(ls -A "$DATA_ROOT/vault-mount/vault" 2>/dev/null)" ] && echo yes || echo no; }
# The audit log only grows (a host start appends rows), so what must survive is its prefix up to the head seen before the upgrade, and an unbroken hash chain.
AUDIT_N=""
audit_head() { sql -c "select coalesce(max(seq),0) from audit_log"; }
# Everything the drill must see again after the upgrade, as plain text lines. Needs the cluster open through pg_open.
fingerprint() {
  sql -c "select 'message_versions', count(*)::text from gc_message_version union all select 'message_body_hex', encode(body_ct,'hex') from gc_message_version union all select 'gc_head_seq', head_seq::text from gc union all select 'cards', count(*)::text from tasks union all select 'card_title', title from tasks union all select 'audit_prefix_rows', count(*)::text from audit_log where seq <= $AUDIT_N union all select 'audit_prefix_md5', md5(string_agg(encode(hash,'hex'), ',' order by seq)) from audit_log where seq <= $AUDIT_N union all select 'audit_chain_breaks', count(*)::text from (select prev_hash, lag(hash) over (order by seq) as before from audit_log) c where before is not null and prev_hash <> before union all select 'dek_wrapped_md5', md5(string_agg(encode(wrapped_dek,'hex'),',' order by dek_id)) from column_dek union all select 'tables', count(*)::text from information_schema.tables where table_schema='public' union all select 'extensions', string_agg(extname || ' ' || extversion, ',' order by extname) from pg_extension where extname <> 'plpgsql' union all select 'indexes', count(*)::text from pg_indexes where schemaname='public' union all select 'vector_probe', count(*) || '|' || sum(id) || '|' || md5(string_agg(note || '|' || embedding::text, ',' order by id)) from pg_upgrade_probe" 2>&1 | tr '|' ' '
  echo "vault_sealed_sha $(vault_sealed_sha)"
  echo "vault_plain_left $(vault_plain_left)"
  echo "sealed_password_sha256 $(sha256sum "$DATA_ROOT/secrets/managed-postgres-superuser.sealed" | cut -d' ' -f1)"
}

if [ "$SKIP_INSTALL" -eq 0 ]; then
  step "clean managed install on PostgreSQL $OLD_MAJOR with the $NEW_MAJOR binaries linked"
  flags=(--development --keep-running --no-recovery-check --pg-major "$OLD_MAJOR" --extra-pg-major "$NEW_MAJOR" --prefix "$PREFIX" --log "$LOG.install")
  [ "$SKIP_PREREQS" -eq 1 ] && flags+=(--skip-prereqs)
  bash "$ROOT/scripts/install/install-linux.sh" "${flags[@]}" >"$LOG.install.out" 2>&1 || { tail -n 20 "$LOG.install" | tee -a "$LOG"; die "install-linux.sh failed"; }
  ok
fi
[ -f "$APP_DIR/Bazaar.Server.Host.dll" ] || die "no install at $PREFIX"
[ -f "$BUNDLE_ROOT/$NEW_MAJOR/bin/pg_upgrade" ] || die "the PostgreSQL $NEW_MAJOR binaries are not linked at $BUNDLE_ROOT/$NEW_MAJOR (install with --extra-pg-major $NEW_MAJOR)"

step "write real state (chat message, board card, Vault note, pgvector probe)"
stop_host; pg_open "$OLD_MAJOR" || die "could not open the cluster"
[ "$(sql -c 'show server_version_num' | cut -c1-2)" = "$OLD_MAJOR" ] || die "the install is not running PostgreSQL $OLD_MAJOR"
sql <<'SQL' || die "seed SQL failed"
begin;
do $$
declare g uuid; creator uuid; n bigint;
begin
  select gc_id, created_by into g, creator from gc order by created_at limit 1;
  select coalesce(max(seq),0) + 1 into n from gc_event where gc_id = g;
  insert into gc_event(gc_id, seq, kind, author_kind, author_id, source_trust, message_id, version, payload)
    values (g, n, 'message', 'human', creator, 'owner', '01a25d99-0000-7000-8000-000000000001', 1, '{"drill":"pre-backup message"}');
  insert into gc_message(gc_id, message_id, first_seq, author_id) values (g, '01a25d99-0000-7000-8000-000000000001', n, creator);
  insert into gc_message_version(gc_id, message_id, version, seq, body_ct, body_nonce, key_id, editor_id)
    values (g, '01a25d99-0000-7000-8000-000000000001', 1, n, '\x6472696c6c', '\x00', (select dek_id from column_dek limit 1), creator);
  update gc set head_seq = n where gc_id = g;
end $$;
insert into kanban_project(project_id, name) values ('01a25d99-0000-7000-8000-0000000000a1', 'Drill project');
insert into tasks(project_id, title, state, origin_gc_id)
  select '01a25d99-0000-7000-8000-0000000000a1', 'Drill card', 'ready', gc_id from gc order by created_at limit 1;
insert into entry_ref(gc_id, seq, ref_kind, ref_id, snapshot)
  select gc_id, head_seq, 'task', 'drill-card', '{"title":"Drill card","note":"drill-sealed-value"}' from gc order by created_at limit 1;
commit;
SQL
sql <<'SQL' || die "pgvector probe SQL failed"
create extension if not exists vector;
create table pg_upgrade_probe (id int primary key, note text not null, embedding vector(3) not null);
insert into pg_upgrade_probe select g, 'row ' || g, ('[' || g || ',' || (g + 1) || ',' || (g + 2) || ']')::vector from generate_series(1, 500) g;
create index pg_upgrade_probe_hnsw on pg_upgrade_probe using hnsw (embedding vector_l2_ops);
SQL
# The install's setup made the default Vault through the sealed provider, so the Vault note is its sealed Constitution; no plaintext copy may be left.
[ "$(vault_plain_left)" = "no" ] || die "a plaintext Vault is left on disk with the host stopped"
find "$DATA_ROOT/sealed" -type f | grep -q . || die "no sealed Vault files exist"
pg_close
pg_open "$OLD_MAJOR" || die "could not reopen the cluster"
AUDIT_N="$(audit_head)"; [ "${AUDIT_N:-0}" -gt 0 ] || die "no audit rows"
log "audit head before the upgrade: $AUDIT_N"
fingerprint | sort > "$WORK/fingerprint.before" || die "fingerprint failed"
pg_close
cat "$WORK/fingerprint.before" | tee -a "$LOG"
[ "$(grep -c . "$WORK/fingerprint.before")" -ge 13 ] || die "the fingerprint is incomplete"
grep -q '^vector_probe 500 ' "$WORK/fingerprint.before" || die "the pgvector probe is missing from the fingerprint"
ok

step "negative checks: the upgrade is refused while the host runs, for a skipped major, and for an unsupported one"
start_host || die "host did not start"
out="$(host db upgrade --to $NEW_MAJOR 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "is running" <<<"$out" || die "an upgrade while the host runs was not refused"
stop_host
out="$(host db upgrade --to 20 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "one major at a time" <<<"$out" || die "an upgrade to a skipped major was not refused"
[ -f "$DATA_ROOT/pg/$NEW_MAJOR/data/PG_VERSION" ] && die "a refused upgrade left a PostgreSQL $NEW_MAJOR cluster behind"
ok

step "db upgrade --to $NEW_MAJOR (dump restore point, pg_upgrade --check, copy-mode pg_upgrade)"
host db upgrade --to "$NEW_MAJOR" > "$WORK/upgrade.out" 2>&1; rc=$?; cat "$WORK/upgrade.out" | tee -a "$LOG"
[ "$rc" -eq 0 ] || die "db upgrade failed (exit $rc)"
grep -q "Upgraded PostgreSQL $OLD_MAJOR to $NEW_MAJOR" "$WORK/upgrade.out" || die "db upgrade did not report the upgrade"
grep -q "Data volume marker now records cluster" "$WORK/upgrade.out" || die "db upgrade did not move the cluster's system identifier in the data volume marker (doc 63)"
DUMP="$(sed -n 's/.*Restore point: \(.*\.dump\)\..*/\1/p' "$WORK/upgrade.out")"; log "restore point: $DUMP"
[ -s "$DUMP" ] || die "no restore point dump at '$DUMP'"
[ "$(cat "$DATA_ROOT/pg/$NEW_MAJOR/data/PG_VERSION")" = "$NEW_MAJOR" ] || die "the new data directory is not PostgreSQL $NEW_MAJOR"
for _ in $(seq 1 30); do pgrep -u "$SVC_USER" -x postgres >/dev/null || break; sleep 1; done   # pg_upgrade stops its own servers just before it exits
pgrep -u "$SVC_USER" -x postgres >/dev/null && die "a postgres process is still running after db upgrade"
ok

step "rollback proof: the PostgreSQL $OLD_MAJOR directory is intact and opens with the state of the fingerprint"
pg_open "$OLD_MAJOR" || die "the old cluster did not start after the upgrade"
fingerprint | sort > "$WORK/fingerprint.old"; pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.old" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "the PostgreSQL $OLD_MAJOR directory changed during the upgrade"
ok

step "start the host on PostgreSQL $NEW_MAJOR and check readiness"
CUR_MAJOR=$NEW_MAJOR
start_host || die "the host did not become ready on PostgreSQL $NEW_MAJOR"
curl -sS -m 5 "$STATUS/health/ready" | tee -a "$LOG"; echo | tee -a "$LOG"
grep -iE "data_volume_identity_mismatch|refus" "$HOST_LOG" | head -5 | tee -a "$LOG"
ok

step "verify every piece of state on PostgreSQL $NEW_MAJOR against the fingerprint"
stop_host; pg_open "$NEW_MAJOR" || die "could not open the upgraded cluster"
[ "$(sql -c 'show server_version_num' | cut -c1-2)" = "$NEW_MAJOR" ] || die "the cluster is not PostgreSQL $NEW_MAJOR"
fingerprint | sort > "$WORK/fingerprint.after"
PLAN="$(sql -c "set enable_seqscan = off; explain select id from pg_upgrade_probe order by embedding <-> '[1,2,3]' limit 5")"
grep -q "pg_upgrade_probe_hnsw" <<<"$PLAN" || { echo "$PLAN" | tee -a "$LOG"; die "the HNSW index is not used on PostgreSQL $NEW_MAJOR"; }
pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.after" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "state differs after the upgrade"
ok

step "restart the host twice on PostgreSQL $NEW_MAJOR and verify again"
start_host || die "the host did not restart"
stop_host; start_host || die "the host did not restart a second time"
stop_host; pg_open "$NEW_MAJOR" || die "could not open the cluster after the restarts"
fingerprint | sort > "$WORK/fingerprint.restart"; pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.restart" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "state differs after the restarts"
grep -iE "ERROR|exception" "$HOST_LOG" | grep -v "registered no health contract" | head -5 | tee -a "$LOG"
ok

step "the first backup on PostgreSQL $NEW_MAJOR verifies (doc 33 step 5)"
# `db backup` is the verified pg_dump of the managed cluster. `instance backup` (physical, pg_basebackup) is drilled next: it runs on the owner connection
# (doc 42 section 6.8), because the application role has no REPLICATION right.
host db backup --keep 3 > "$WORK/backup.out" 2>&1; rc=$?; cat "$WORK/backup.out" | tee -a "$LOG"
[ "$rc" -eq 0 ] || die "db backup failed on PostgreSQL $NEW_MAJOR"
grep -q "Backup written: .*bazaar-pg$NEW_MAJOR-" "$WORK/backup.out" || die "the backup is not a PostgreSQL $NEW_MAJOR dump"
for _ in $(seq 1 30); do pgrep -u "$SVC_USER" -x postgres >/dev/null || break; sleep 1; done
ok

step "instance backup on PostgreSQL $NEW_MAJOR runs on the owner connection (doc 42 section 6.8)"
rm -rf "$WORK/bundle19"
host instance backup --to "$WORK/bundle19" > "$WORK/ibackup.out" 2>&1; rc=$?; cat "$WORK/ibackup.out" | tee -a "$LOG"
[ "$rc" -eq 0 ] || die "instance backup failed on PostgreSQL $NEW_MAJOR (exit $rc)"
[ -s "$WORK/bundle19/manifest.json" ] || die "instance backup wrote no manifest"
for _ in $(seq 1 30); do pgrep -u "$SVC_USER" -x postgres >/dev/null || break; sleep 1; done
ok

step "db rollback to PostgreSQL $OLD_MAJOR: refused without --confirm, dumps the $NEW_MAJOR cluster, moves the marker back, the host starts on $OLD_MAJOR"
pg_open "$NEW_MAJOR" || die "could not open the upgraded cluster"
sql -c "create table rollback_probe(note text); insert into rollback_probe values ('written on $NEW_MAJOR after the upgrade')" >/dev/null || die "could not write the probe row on $NEW_MAJOR"
pg_close
out="$(host db rollback --to $OLD_MAJOR 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "Add --confirm" <<<"$out" || die "a rollback without --confirm was not refused"
host db rollback --to 17 --confirm > "$WORK/rollback17.out" 2>&1; cat "$WORK/rollback17.out" | tee -a "$LOG"
grep -q "one major at a time" "$WORK/rollback17.out" || die "a rollback of two majors was not refused"
start_host || die "the host did not start on PostgreSQL $NEW_MAJOR before the rollback"
out="$(host db rollback --to $OLD_MAJOR --confirm 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "is running" <<<"$out" || die "a rollback while the host runs was not refused"
stop_host
host db rollback --to "$OLD_MAJOR" --confirm > "$WORK/rollback.out" 2>&1; rc=$?; cat "$WORK/rollback.out" | tee -a "$LOG"
[ "$rc" -eq 0 ] || die "db rollback failed (exit $rc)"
grep -q "Rolled back PostgreSQL $NEW_MAJOR to $OLD_MAJOR" "$WORK/rollback.out" || die "db rollback did not report the rollback"
RDUMP="$(sed -n 's/.*Dump of the [0-9]* cluster: \(.*\.dump\)\..*/\1/p' "$WORK/rollback.out")"; log "rollback dump: $RDUMP"
[ -s "$RDUMP" ] || die "no dump of the $NEW_MAJOR cluster at '$RDUMP'"
TOC="$("$BUNDLE_ROOT/$NEW_MAJOR/bin/pg_restore" -l "$RDUMP")"; grep -q rollback_probe <<<"$TOC" || die "the rollback dump does not hold the row written on $NEW_MAJOR"
for _ in $(seq 1 30); do pgrep -u "$SVC_USER" -x postgres >/dev/null || break; sleep 1; done
CUR_MAJOR=$OLD_MAJOR
start_host || die "the host did not start on PostgreSQL $OLD_MAJOR after the rollback"
curl -sS -m 5 "$STATUS/health/ready" | tee -a "$LOG"; echo | tee -a "$LOG"
stop_host; pg_open "$OLD_MAJOR" || die "could not open the rolled-back cluster"
fingerprint | sort > "$WORK/fingerprint.rollback"; pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.rollback" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "state differs after the rollback"
ok

log "=== SUMMARY: PostgreSQL $OLD_MAJOR to $NEW_MAJOR upgrade drill passed in ${SECONDS}s; log $LOG; work folder $WORK"
exit 0
