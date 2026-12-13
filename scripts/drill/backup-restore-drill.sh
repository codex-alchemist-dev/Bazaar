#!/usr/bin/env bash
# Backup and restore drill on a clean managed Linux install (doc 33, "Local instance bundle" [PROPOSED]; runbook docs/runbooks/backup-restore-drill.md).
# This is the release gate for backup and restore: it installs a clean managed instance with scripts/install/install-linux.sh, writes real state
# (a chat message with its event, a board card, the sealed Vault, one sealed column value), takes an `instance backup` while the host runs, destroys the data root and the
# boot root, runs `instance restore` with the escrowed KEK, starts the host, checks every piece of state, the KEK custody and the sealed
# columns, restarts the host and checks again. Exit 0 = every check passed; non-zero = the first failed step (the log says which).
#
#   sudo scripts/drill/backup-restore-drill.sh [--prefix DIR] [--log FILE] [--skip-install] [--skip-prereqs] [--no-extras] [--extras-only] [--work DIR]
#
# After the base drill, the extras (doc 33, "Live WAL archive, offsite run and instance export" [PROPOSED]) run on the same install: the cluster archives
# its WAL through the host's own wal-archive command (settings from configuration), an `instance export` is imported on empty roots and must match the
# fingerprint, a point-in-time restore keeps the row written before the target time and drops the one after, and the export and the WAL archive go to a local
# restic repository (restic must be installed) and come back byte for byte through `offsite pull`. --no-extras skips them; --extras-only (with --work of an earlier full run) repeats only them.
# --skip-install reuses an install made earlier with install-linux.sh --development --keep-running at the same prefix.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PREFIX="${BAZAAR_INSTALL_PREFIX:-/opt/bazaar}"
LOG="${BAZAAR_DRILL_LOG:-$ROOT/drill-$(date -u +%Y%m%dT%H%M%SZ).log}"
WORK=""; SKIP_INSTALL=0; SKIP_PREREQS=0; EXTRAS=1; EXTRAS_ONLY=0
while [ $# -gt 0 ]; do
  case "$1" in
    --prefix) PREFIX="$2"; shift 2 ;;
    --log) LOG="$2"; shift 2 ;;
    --work) WORK="$2"; shift 2 ;;
    --skip-install) SKIP_INSTALL=1; shift ;;
    --skip-prereqs) SKIP_PREREQS=1; shift ;;
    --no-extras) EXTRAS=0; shift ;;
    --extras-only) EXTRAS_ONLY=1; shift ;;
    *) echo "unknown option: $1" >&2; exit 64 ;;
  esac
done
[ "$(id -u)" -eq 0 ] || { echo "run as root (sudo)." >&2; exit 64; }

DATA_ROOT="$PREFIX/data"; APP_DIR="$PREFIX/app"; BOOT_ROOT="$PREFIX/boot"; BUNDLE_ROOT="$PREFIX/pg"
STATUS_PORT="${BAZAAR_STATUS_PORT:-7390}"; STATUS="http://127.0.0.1:$STATUS_PORT"
DB_PORT="${BAZAAR_DB_PORT:-54320}"; SVC_USER=bazaar; PG_MAJOR=18; PGBIN="$BUNDLE_ROOT/$PG_MAJOR/bin"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"; export PATH="$DOTNET_ROOT:$PATH"
WORK="${WORK:-$(mktemp -d /tmp/bazaar-drill.XXXXXX)}"; BUNDLE="$WORK/bundle"; ESCROW="$WORK/kek-escrow"; HOST_LOG="$PREFIX/host.log"
mkdir -p "$(dirname "$LOG")" "$WORK"; : > "$LOG"
log() { printf '%s %s\n' "$(date -u +%FT%TZ)" "$*" | tee -a "$LOG"; }
STEP=0; step() { STEP=$((STEP+1)); STEP_NAME="$1"; log "=== step $STEP: $1"; }
ok() { log "--- ok: $STEP_NAME"; }
die() { log "!!! FAILED at step $STEP ($STEP_NAME): $*"; log "log: $LOG"; exit 1; }

host_env=(
  "HOME=$PREFIX" "DOTNET_ROOT=$DOTNET_ROOT" "PATH=$DOTNET_ROOT:$PATH" "DOTNET_CLI_HOME=$PREFIX/dotnet-home" "DOTNET_CLI_TELEMETRY_OPTOUT=1" "DOTNET_NOLOGO=1"
  "Bazaar__Host__BootRoot=$BOOT_ROOT" "Bazaar__Host__DataRoot=$DATA_ROOT"
  "Bazaar__Database__Mode=Managed" "Bazaar__Database__BundleRoot=$BUNDLE_ROOT" "Bazaar__Database__DataRoot=$DATA_ROOT" "Bazaar__Database__Port=$DB_PORT"
  "Bazaar__Http__BlobRoot=$DATA_ROOT/blobs" "DOTNET_ENVIRONMENT=Development"
  "Bazaar__Host__DataVolume__DevOptOut=true" "Bazaar__SealedVault__MountRootAttested=true" "Bazaar__SealedGit__TempRoot=$DATA_ROOT/vault-mount/tmp"
  "Bazaar__Ops__DataDirectory=$DATA_ROOT/ops" "Bazaar__Kodo__DataDirectory=$DATA_ROOT/kodo"
)
as_svc() { runuser -u "$SVC_USER" -- env "${host_env[@]}" "$@"; }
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
  : > "$HOST_LOG"; chown "$SVC_USER:$SVC_USER" "$HOST_LOG"
  ( cd "$APP_DIR"; nohup runuser -u "$SVC_USER" -- env "${host_env[@]}" dotnet Bazaar.Server.Host.dll --Bazaar:Host:Status:Port="$STATUS_PORT" >"$HOST_LOG" 2>&1 & )
  local i
  for i in $(seq 1 180); do
    [ "$(curl -sS -m 3 -o /dev/null -w '%{http_code}' "$STATUS/health/ready" 2>/dev/null)" = "200" ] && { log "host ready after ~${i}s"; return 0; }
    pgrep -u "$SVC_USER" -f 'Bazaar.Server.Host.dll' >/dev/null || { log "host exited:"; tail -n 30 "$HOST_LOG" | tee -a "$LOG"; return 1; }
    sleep 1
  done
  tail -n 30 "$HOST_LOG" | tee -a "$LOG"; return 1
}
# The cluster with a throwaway trust file and a private socket, so the drill can read and write rows without the sealed superuser password.
# The host must be stopped. The cluster's own pg_hba.conf is not touched.
TRUST_HBA="$WORK/trust_hba.conf"; SOCK="$WORK/sock"
PG_EXTRA_OPTS=""
pg_open() {
  mkdir -p "$SOCK"; chown "$SVC_USER" "$SOCK" "$WORK"; printf 'local all all trust\nhost all all 127.0.0.1/32 trust\nhost replication all 127.0.0.1/32 trust\n' > "$TRUST_HBA"; chmod 644 "$TRUST_HBA"
  runuser -u "$SVC_USER" -- "$PGBIN/pg_ctl" -D "$DATA_ROOT/pg/$PG_MAJOR/data" -o "-p $DB_PORT -h 127.0.0.1 -c unix_socket_directories=$SOCK -c hba_file=$TRUST_HBA $PG_EXTRA_OPTS" -l "$WORK/pg.log" -w start >/dev/null
}
pg_close() { runuser -u "$SVC_USER" -- "$PGBIN/pg_ctl" -D "$DATA_ROOT/pg/$PG_MAJOR/data" -m fast -w stop >/dev/null; }
sql() { "$PGBIN/psql" -h 127.0.0.1 -p "$DB_PORT" -U bazaar_admin postgres -v ON_ERROR_STOP=1 -Atq "$@"; }
# The Vault is always sealed (doc 61): at rest it is ciphertext under $DATA_ROOT/sealed, and the plaintext mount exists only while the host runs.
# The drill therefore fingerprints the sealed files (names and bytes) and checks that no plaintext Vault is left on disk.
vault_sealed_sha() { (cd "$DATA_ROOT/sealed" && find . -type f ! -name scope.lock ! -name scope.lease | sort | xargs -r sha256sum | sha256sum | cut -d' ' -f1); }
vault_plain_left() { [ -d "$DATA_ROOT/vault-mount/vault" ] && [ -n "$(ls -A "$DATA_ROOT/vault-mount/vault" 2>/dev/null)" ] && echo yes || echo no; }
# The audit log only grows (a restart and the checks themselves append rows), so what must survive is its prefix up to the head seen before the
# backup, and an unbroken hash chain. AUDIT_N is that head; empty means "now".
AUDIT_N=""
audit_head() { sql -c "select coalesce(max(seq),0) from audit_log"; }
# Everything the drill must see again after a restore, as plain text lines. Needs the cluster open through pg_open.
fingerprint() {
  sql -c "select 'message_versions', count(*)::text from gc_message_version union all select 'message_body_hex', encode(body_ct,'hex') from gc_message_version union all select 'gc_head_seq', head_seq::text from gc union all select 'cards', count(*)::text from tasks union all select 'card_title', title from tasks union all select 'audit_prefix_rows', count(*)::text from audit_log where seq <= $AUDIT_N union all select 'audit_prefix_md5', md5(string_agg(encode(hash,'hex'), ',' order by seq)) from audit_log where seq <= $AUDIT_N union all select 'audit_chain_breaks', count(*)::text from (select prev_hash, lag(hash) over (order by seq) as before from audit_log) c where before is not null and prev_hash <> before union all select 'entry_ref_sealed_rows', count(*)::text from entry_ref where snapshot_ct is not null union all select 'entry_ref_plain_rows', count(*)::text from entry_ref where snapshot_ct is null union all select 'entry_ref_sealed_value', encode(snapshot_ct,'hex') || ' ' || encode(snapshot_nonce,'hex') || ' ' || snapshot_key_id::text from entry_ref where snapshot_ct is not null union all select 'dek_wrapped_md5', md5(string_agg(encode(wrapped_dek,'hex'),',' order by dek_id)) from column_dek union all select 'tables', count(*)::text from information_schema.tables where table_schema='public'" 2>&1 | tr '|' ' '
  echo "vault_sealed_sha $(vault_sealed_sha)"
  echo "vault_plain_left $(vault_plain_left)"
  echo "sealed_password_sha256 $(sha256sum "$DATA_ROOT/secrets/managed-postgres-superuser.sealed" | cut -d' ' -f1)"
  echo "config_sha256 $(cat "$DATA_ROOT"/config/*.json | sha256sum | cut -d' ' -f1)"
}

if [ "$EXTRAS_ONLY" -eq 0 ]; then
if [ "$SKIP_INSTALL" -eq 0 ]; then
  step "clean managed install"
  flags=(--development --keep-running --no-recovery-check --prefix "$PREFIX" --log "$LOG.install")
  [ "$SKIP_PREREQS" -eq 1 ] && flags+=(--skip-prereqs)
  bash "$ROOT/scripts/install/install-linux.sh" "${flags[@]}" >"$LOG.install.out" 2>&1 || { tail -n 20 "$LOG.install" | tee -a "$LOG"; die "install-linux.sh failed"; }
  ok
fi
[ -f "$APP_DIR/Bazaar.Server.Host.dll" ] || die "no install at $PREFIX"

step "write real state (chat message, board card, Vault note)"
stop_host; pg_open || die "could not open the cluster"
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
# The install's setup made the default Vault through the sealed provider, so the Vault note is its sealed Constitution; no plaintext copy may be left.
[ "$(vault_plain_left)" = "no" ] || die "a plaintext Vault is left on disk with the host stopped"
find "$DATA_ROOT/sealed" -type f | grep -q . || die "no sealed Vault files exist"
# A real sealed-column value: the operator seals the plain entry_ref row with the host's own command (doc 63 section 9), host stopped, so the
# backup carries a ciphertext that only the KEK chain can open. The seal runs before the audit head is read because it appends audit rows.
pg_close
# The command starts the managed cluster itself and leaves it running, so its output goes to a file (a command substitution would wait for the
# cluster's inherited pipe) and the cluster is stopped before the drill reopens it with its own trust file.
host storage seal-backfill --table entry_ref --maintenance --confirm-backup > "$WORK/seal.out" 2>&1; out="$(cat "$WORK/seal.out")"; echo "$out" | tee -a "$LOG"
pg_close 2>/dev/null; sleep 2
grep -q "done: 1 rows sealed in entry_ref" <<<"$out" || die "the drill row was not sealed"
pg_open || die "could not reopen the cluster"
[ "$(sql -c "select count(*) from entry_ref where snapshot_ct is not null and snapshot is null")" = "1" ] || die "the sealed row still holds plain text"
AUDIT_N="$(audit_head)"; [ "${AUDIT_N:-0}" -gt 0 ] || die "no audit rows"
log "audit head before the backup: $AUDIT_N"
echo "$AUDIT_N" > "$WORK/audit_n"
fingerprint | sort > "$WORK/fingerprint.before" || die "fingerprint failed"
pg_close
cat "$WORK/fingerprint.before" | tee -a "$LOG"
[ "$(grep -c . "$WORK/fingerprint.before")" -ge 16 ] || die "the fingerprint is incomplete"
ok

step "instance backup while the host runs"
start_host || die "host did not start"
rm -rf "$BUNDLE"
host instance backup --to "$BUNDLE" 2>&1 | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "instance backup failed"
[ -f "$BUNDLE/manifest.json" ] || die "no manifest"
ls "$BUNDLE/boot/keys" >/dev/null 2>&1 && die "the KEK is in the bundle"
find "$BUNDLE" -name 'kek.bin*' | grep -q . && die "a KEK file is in the bundle"
log "escrowing the KEK offline copy (outside the bundle and the install)"
rm -rf "$ESCROW"; cp -a "$BOOT_ROOT/keys" "$ESCROW"
ok

step "negative checks: a populated target and a tampered bundle are refused"
stop_host
out="$(host instance restore --from "$BUNDLE" --kek "$ESCROW" 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "not empty" <<<"$out" || die "restore over a populated install was not refused"
out="$(host instance backup --to "$BUNDLE" 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "already exists" <<<"$out" || die "backup over an existing folder was not refused"
ok

step "disaster: destroy the data root and the boot root"
rm -rf "$DATA_ROOT" "$BOOT_ROOT"; mkdir -p "$DATA_ROOT" "$BOOT_ROOT"; chown "$SVC_USER:$SVC_USER" "$DATA_ROOT" "$BOOT_ROOT"
ok

step "negative control: a wrong KEK restores files but the host must refuse to start"
WRONG="$WORK/kek-wrong"; rm -rf "$WRONG"; mkdir -p "$WRONG"; head -c 64 /dev/urandom > "$WRONG/kek.bin"
host instance restore --from "$BUNDLE" --kek "$WRONG" 2>&1 | tail -2 | tee -a "$LOG"
if start_host >/dev/null 2>&1; then die "the host started with a wrong KEK"; fi
log "the host refused to start with a wrong KEK, as it must"
stop_host; rm -rf "$DATA_ROOT" "$BOOT_ROOT"; mkdir -p "$DATA_ROOT" "$BOOT_ROOT"; chown "$SVC_USER:$SVC_USER" "$DATA_ROOT" "$BOOT_ROOT"
ok

step "instance restore with the escrowed KEK"
cp -a "$BUNDLE" "$BUNDLE.tampered"; echo x >> "$BUNDLE.tampered/data/config/custody.json"
out="$(host instance restore --from "$BUNDLE.tampered" --kek "$ESCROW" 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "does not match the manifest" <<<"$out" || die "a tampered bundle was not refused"
[ -z "$(ls -A "$DATA_ROOT")" ] || die "a refused restore wrote into the data root"
rm -rf "$BUNDLE.tampered"
host instance restore --from "$BUNDLE" --kek "$ESCROW" 2>&1 | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "instance restore failed"
ok

step "start the restored host (data volume guard, KEK, sealed password) and check readiness"
start_host || die "the restored host did not become ready"
curl -sS -m 5 "$STATUS/health/ready" | tee -a "$LOG"; echo | tee -a "$LOG"
# The admin status file (doc 58) is written under the data root, and the bundle leaves that folder out, so this one is the restored host's own.
for _ in $(seq 1 30); do [ -s "$DATA_ROOT/ops/server-status.json" ] && break; sleep 1; done
[ -s "$DATA_ROOT/ops/server-status.json" ] || die "the host wrote no status file under the data root"
grep -qi "permission denied" "$HOST_LOG" && die "the host log reports a permission denied"
ok

step "sealed columns and the data encryption keys open under the restored KEK"
host storage seal-backfill verify > "$WORK/verify.out" 2>&1; rc=$?; out="$(cat "$WORK/verify.out")"; echo "$out" | tee -a "$LOG"; [ "$rc" -eq 0 ] || die "seal-backfill verify failed after restore"
grep -q "verify entry_ref.snapshot: plain remaining 0, both forms 0, neither 0, sampled 1, failed to open 0" <<<"$out" || die "the sealed entry_ref row did not open under the restored KEK"
ok

step "verify every piece of state against the fingerprint taken before the backup"
stop_host; pg_open || die "could not open the restored cluster"
fingerprint | sort > "$WORK/fingerprint.after"; pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.after" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "state differs after the restore"
ok

step "restart the restored host and verify again"
start_host || die "the host did not restart"
stop_host; start_host || die "the host did not restart a second time"
stop_host; pg_open || die "could not open the cluster after the restart"
fingerprint | sort > "$WORK/fingerprint.restart"; pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.restart" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "state differs after the restart"
grep -iE "ERROR|exception" "$HOST_LOG" | grep -v "registered no health contract" | head -5 | tee -a "$LOG"
ok

fi
if [ "$EXTRAS_ONLY" -eq 1 ]; then AUDIT_N="$(cat "$WORK/audit_n")"; [ -f "$WORK/fingerprint.before" ] || die "--extras-only needs --work of an earlier full run"; fi
if [ "$EXTRAS" -eq 1 ]; then
WAL0="$PREFIX/wal0"; WAL1="$PREFIX/wal1"; EXPORT="$WORK/export"; PITR_BUNDLE="$WORK/pitr-bundle"; RESTIC_REPO="$WORK/restic-repo"
RESTIC_CREDS="$WORK/restic.creds"; PULLED="$WORK/pulled"; PULLED_WAL="$WORK/pulled-wal"
command -v restic >/dev/null || die "restic is not installed (apt-get install restic); the extras need it"
reset_roots() {
  stop_host; pg_close 2>/dev/null; pgrep -u "$SVC_USER" -x postgres >/dev/null && { pkill -u "$SVC_USER" -x postgres; sleep 2; }
  rm -rf "$DATA_ROOT" "$BOOT_ROOT"; mkdir -p "$DATA_ROOT" "$BOOT_ROOT"; chown "$SVC_USER:$SVC_USER" "$DATA_ROOT" "$BOOT_ROOT"
}
# Waits until a restored cluster has finished archive recovery and accepts writes (pg_ctl -w returns while it is still read-only).
wait_promoted() { local i; for i in $(seq 1 60); do [ "$(sql -c 'select pg_is_in_recovery()' 2>/dev/null)" = "f" ] && return 0; sleep 1; done; return 1; }
archive_env() {
  # The cluster settings the host passes to PostgreSQL from configuration (Bazaar:Database:ServerSettings), as the install script does with --wal-archive.
  local dir="$1"
  host_env_archive=("Bazaar__Database__ServerSettings__archive_mode=on" "Bazaar__Database__ServerSettings__archive_timeout=30s"
    "Bazaar__Database__ServerSettings__archive_command=$DOTNET_ROOT/dotnet $APP_DIR/Bazaar.Server.Host.dll wal-archive --source \"%p\" --name \"%f\" --to $dir")
}

step "extras 1: the host archives WAL from configuration; instance export is imported on empty roots"
reset_roots; host instance restore --from "$BUNDLE" --kek "$ESCROW" 2>&1 | tail -1 | tee -a "$LOG"
rm -rf "$WAL0" "$EXPORT"; install -d -o "$SVC_USER" -g "$SVC_USER" "$WAL0"
archive_env "$WAL0"; saved_env=("${host_env[@]}"); host_env+=("${host_env_archive[@]}")
start_host || die "the host did not start with archive settings"
out="$(host instance export --to "$EXPORT" --wal "$WAL0" 2>&1)"; echo "$out" | tee -a "$LOG"; grep -q "WAL files copied" <<<"$out" || die "instance export failed"
[ -d "$EXPORT/wal" ] && [ -n "$(ls -A "$EXPORT/wal")" ] || die "the export has no WAL tail"
out="$(host wal-archive status --to "$WAL0" 2>&1)"; echo "$out" | tee -a "$LOG"; grep -qE "wal-archive: [1-9][0-9]* segments" <<<"$out" || die "the archive holds no segment"
find "$EXPORT" -name 'kek.bin*' | grep -q . && die "a KEK file is in the export"
stop_host; host_env=("${saved_env[@]}")
reset_roots
out="$(host instance restore --from "$EXPORT" --kek "$ESCROW" 2>&1)"; echo "$out" | tee -a "$LOG"; grep -q "replays to the end of the archive" <<<"$out" || die "the export import did not replay the bundled WAL"
pg_open || die "could not open the imported cluster"; wait_promoted || die "the imported cluster never finished recovery"
fingerprint | sort > "$WORK/fingerprint.export"; pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.export" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "state differs after the export import"
start_host || die "the host did not start on the imported export"
stop_host
ok

step "extras 2: point-in-time restore keeps the row before the target time and drops the one after"
reset_roots; host instance restore --from "$BUNDLE" --kek "$ESCROW" 2>&1 | tail -1 | tee -a "$LOG"
rm -rf "$WAL1" "$PITR_BUNDLE"; install -d -o "$SVC_USER" -g "$SVC_USER" "$WAL1"
PG_EXTRA_OPTS="-c archive_mode=on -c archive_timeout=30s -c archive_command='env ${host_env[*]} $DOTNET_ROOT/dotnet $APP_DIR/Bazaar.Server.Host.dll wal-archive --source \"%p\" --name \"%f\" --to $WAL1'"
pg_open || die "could not open the cluster with archiving"
sql -c "create table drill_wal(id serial primary key, note text, at timestamptz default clock_timestamp())"
host instance backup --to "$PITR_BUNDLE" 2>&1 | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "instance backup against the archiving cluster failed"
# The command stops a cluster it adopted when it ends (it cannot tell a manually started one from its own), so the drill reopens it, archiving again.
pg_close 2>/dev/null; pg_open || die "could not reopen the archiving cluster"
sql -c "insert into drill_wal(note) values ('before-target')"; sleep 2
TARGET="$(sql -c "select to_char(clock_timestamp() at time zone 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"')")"; sleep 2
sql -c "insert into drill_wal(note) values ('after-target')"
SWITCHED="$(sql -c "select pg_walfile_name(pg_switch_wal())" | tail -1)"; log "target time $TARGET, last segment $SWITCHED"
for _ in $(seq 1 60); do [ "$(sql -c "select coalesce(last_archived_wal,'') >= '$SWITCHED' from pg_stat_archiver")" = "t" ] && break; sleep 1; done
[ "$(sql -c "select coalesce(last_archived_wal,'') >= '$SWITCHED' from pg_stat_archiver")" = "t" ] || die "the archiver never archived $SWITCHED"
[ "$(sql -c "select failed_count from pg_stat_archiver")" = "0" ] || log "note: the archiver reported failures before it succeeded"
pg_close; PG_EXTRA_OPTS=""
reset_roots
out="$(host instance restore --from "$PITR_BUNDLE" --kek "$ESCROW" --wal "$WAL1" --target-time "$TARGET" 2>&1)"; echo "$out" | tee -a "$LOG"; grep -q "replays to the target time" <<<"$out" || die "the restore did not plan point-in-time recovery"
pg_open || die "could not open the point-in-time cluster"; wait_promoted || die "the point-in-time cluster never finished recovery"
[ "$(sql -c "select string_agg(note, ',' order by id) from drill_wal")" = "before-target" ] || die "point-in-time restore did not stop at the target time: $(sql -c "select string_agg(note, ',' order by id) from drill_wal")"
pg_close
start_host || die "the host did not start after the point-in-time restore"
stop_host
ok

step "extras 3: restic offsite run: push the export and the WAL archive, pull them back, restore from the pulled bundle"
printf 'RESTIC_PASSWORD=drill-restic-password\n' > "$RESTIC_CREDS"; chown "$SVC_USER" "$RESTIC_CREDS"; chmod 600 "$RESTIC_CREDS"
rm -rf "$RESTIC_REPO" "$PULLED" "$PULLED_WAL"; install -d -o "$SVC_USER" -g "$SVC_USER" "$RESTIC_REPO"
offsite() { as_svc env "Bazaar__Backup__Offsite__Target=restic_s3" "Bazaar__Backup__Offsite__Repository=$RESTIC_REPO" "Bazaar__Backup__Offsite__CredentialsRef=file:$RESTIC_CREDS" "Bazaar__Backup__Offsite__KeepDaily=1" "Bazaar__Backup__Offsite__KeepWeekly=1" dotnet "$APP_DIR/Bazaar.Server.Host.dll" offsite "$@"; }
out="$(as_svc dotnet "$APP_DIR/Bazaar.Server.Host.dll" offsite push --from "$EXPORT" --kind bundle 2>&1)"; echo "$out" | tee -a "$LOG"
grep -q "no offsite target is configured" <<<"$out" || die "with no target configured the offsite command must refuse"
offsite push --from "$EXPORT" --kind bundle 2>&1 | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "offsite push of the bundle failed"
offsite push --from "$WAL0" --kind wal 2>&1 | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "offsite push of the WAL archive failed"
offsite push --from "$EXPORT" --kind bundle 2>&1 | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "second offsite push failed"
out="$(offsite list 2>&1)"; echo "$out" | tee -a "$LOG"
# Two bundle pushes with keep-daily 1 and keep-weekly 1: restic prunes the older bundle snapshot; the WAL stream is never pruned. (With the shipped 14 and 4,
# restic keeps both pushes of one day, which is its own rule, so the drill tightens the numbers to make the pruning visible.)
[ "$(grep -c instance-bundle <<<"$out")" -eq 1 ] && [ "$(grep -c wal-archive <<<"$out")" -eq 1 ] || die "the repository does not hold one bundle snapshot (retention) and one WAL snapshot"
grep -rq "drill-restic-password" "$LOG" "$HOST_LOG" && die "the restic password reached a log"
out="$(offsite pull --kind bundle --to "$PULLED" 2>&1)"; echo "$out" | tee -a "$LOG"; BUNDLE_BACK="$(sed -n 's/^offsite pull: restored into //p' <<<"$out")"
out="$(offsite pull --kind wal --to "$PULLED_WAL" 2>&1)"; echo "$out" | tee -a "$LOG"; WAL_BACK="$(sed -n 's/^offsite pull: restored into //p' <<<"$out")"
[ -f "$BUNDLE_BACK/manifest.json" ] || die "the pulled folder is not a bundle"
diff -r "$EXPORT" "$BUNDLE_BACK" >/dev/null || die "the pulled bundle differs from the exported one"
diff -r "$WAL0" "$WAL_BACK" >/dev/null || die "the pulled WAL archive differs from the original"
reset_roots
host instance restore --from "$BUNDLE_BACK" --kek "$ESCROW" 2>&1 | tail -2 | tee -a "$LOG"
pg_open || die "could not open the cluster restored from offsite"; wait_promoted || die "the offsite-restored cluster never finished recovery"
fingerprint | sort > "$WORK/fingerprint.offsite"; pg_close
diff "$WORK/fingerprint.before" "$WORK/fingerprint.offsite" | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "state differs after the offsite round trip"
start_host || die "the host did not start on the offsite-restored install"
ok
fi

log "=== SUMMARY: backup and restore drill passed in ${SECONDS}s; log $LOG; work folder $WORK"
exit 0
