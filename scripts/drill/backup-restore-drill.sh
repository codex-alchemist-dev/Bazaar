#!/usr/bin/env bash
# Backup and restore drill on a clean managed Linux install (doc 33, "Local instance bundle" [PROPOSED]; runbook docs/runbooks/backup-restore-drill.md).
# This is the release gate for backup and restore: it installs a clean managed instance with scripts/install/install-linux.sh, writes real state
# (a chat message with its event, a board card, a Vault note), takes an `instance backup` while the host runs, destroys the data root and the
# boot root, runs `instance restore` with the escrowed KEK, starts the host, checks every piece of state, the KEK custody and the sealed
# columns, restarts the host and checks again. Exit 0 = every check passed; non-zero = the first failed step (the log says which).
#
#   sudo scripts/drill/backup-restore-drill.sh [--prefix DIR] [--log FILE] [--skip-install] [--skip-prereqs] [--work DIR]
#
# --skip-install reuses an install made earlier with install-linux.sh --development --keep-running at the same prefix.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PREFIX="${BAZAAR_INSTALL_PREFIX:-/opt/bazaar}"
LOG="${BAZAAR_DRILL_LOG:-$ROOT/drill-$(date -u +%Y%m%dT%H%M%SZ).log}"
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
  "Bazaar__Host__DataVolume__DevOptOut=true"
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
pg_open() {
  mkdir -p "$SOCK"; chown "$SVC_USER" "$SOCK" "$WORK"; printf 'local all all trust\nhost all all 127.0.0.1/32 trust\n' > "$TRUST_HBA"; chmod 644 "$TRUST_HBA"
  runuser -u "$SVC_USER" -- "$PGBIN/pg_ctl" -D "$DATA_ROOT/pg/$PG_MAJOR/data" -o "-p $DB_PORT -h 127.0.0.1 -c unix_socket_directories=$SOCK -c hba_file=$TRUST_HBA" -l "$WORK/pg.log" -w start >/dev/null
}
pg_close() { runuser -u "$SVC_USER" -- "$PGBIN/pg_ctl" -D "$DATA_ROOT/pg/$PG_MAJOR/data" -m fast -w stop >/dev/null; }
sql() { "$PGBIN/psql" -h 127.0.0.1 -p "$DB_PORT" -U bazaar_admin postgres -v ON_ERROR_STOP=1 -Atq "$@"; }
vault_git() { git -c safe.directory="$DATA_ROOT/vault" -C "$DATA_ROOT/vault" "$@"; }
# The audit log only grows (a restart and the checks themselves append rows), so what must survive is its prefix up to the head seen before the
# backup, and an unbroken hash chain. AUDIT_N is that head; empty means "now".
AUDIT_N=""
audit_head() { sql -c "select coalesce(max(seq),0) from audit_log"; }
# Everything the drill must see again after a restore, as plain text lines. Needs the cluster open through pg_open.
fingerprint() {
  sql -c "select 'message_versions', count(*)::text from gc_message_version union all select 'message_body_hex', encode(body_ct,'hex') from gc_message_version union all select 'gc_head_seq', head_seq::text from gc union all select 'cards', count(*)::text from tasks union all select 'card_title', title from tasks union all select 'audit_prefix_rows', count(*)::text from audit_log where seq <= $AUDIT_N union all select 'audit_prefix_md5', md5(string_agg(encode(hash,'hex'), ',' order by seq)) from audit_log where seq <= $AUDIT_N union all select 'audit_chain_breaks', count(*)::text from (select prev_hash, lag(hash) over (order by seq) as before from audit_log) c where before is not null and prev_hash <> before union all select 'dek_wrapped_md5', md5(string_agg(encode(wrapped_dek,'hex'),',' order by dek_id)) from column_dek union all select 'tables', count(*)::text from information_schema.tables where table_schema='public'" 2>&1 | tr '|' ' '
  echo "vault_head $(vault_git rev-parse HEAD)"
  echo "vault_note $(cat "$DATA_ROOT/vault/Drill.md")"
  echo "sealed_password_sha256 $(sha256sum "$DATA_ROOT/secrets/managed-postgres-superuser.sealed" | cut -d' ' -f1)"
  echo "config_sha256 $(cat "$DATA_ROOT"/config/*.json | sha256sum | cut -d' ' -f1)"
}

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
insert into gc_event(gc_id, seq, kind, author_kind, author_id, source_trust, message_id, version, payload)
  select g.gc_id, 1, 'message', 'human', g.created_by, 'owner', '01a25d99-0000-7000-8000-000000000001', 1, '{"drill":"pre-backup message"}' from gc g order by g.created_at limit 1;
insert into gc_message(gc_id, message_id, first_seq, author_id)
  select g.gc_id, '01a25d99-0000-7000-8000-000000000001', 1, g.created_by from gc g order by g.created_at limit 1;
insert into gc_message_version(gc_id, message_id, version, seq, body_ct, body_nonce, key_id, editor_id)
  select g.gc_id, '01a25d99-0000-7000-8000-000000000001', 1, 1, '\x6472696c6c', '\x00', (select dek_id from column_dek limit 1), g.created_by from gc g order by g.created_at limit 1;
update gc set head_seq = 1 where gc_id = (select gc_id from gc order by created_at limit 1);
insert into kanban_project(project_id, name) values ('01a25d99-0000-7000-8000-0000000000a1', 'Drill project');
insert into tasks(project_id, title, state, origin_gc_id)
  select '01a25d99-0000-7000-8000-0000000000a1', 'Drill card', 'ready', gc_id from gc order by created_at limit 1;
commit;
SQL
as_svc bash -c "cd '$DATA_ROOT/vault' && echo '# Drill note' > Drill.md && git add Drill.md && git -c user.name=drill -c user.email=drill@example.invalid commit -qm 'drill note'" || die "vault note failed"
AUDIT_N="$(audit_head)"; [ "${AUDIT_N:-0}" -gt 0 ] || die "no audit rows"
log "audit head before the backup: $AUDIT_N"
fingerprint | sort > "$WORK/fingerprint.before" || die "fingerprint failed"
pg_close
cat "$WORK/fingerprint.before" | tee -a "$LOG"
[ "$(grep -c . "$WORK/fingerprint.before")" -ge 13 ] || die "the fingerprint is incomplete"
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
ok

step "sealed columns and the data encryption keys open under the restored KEK"
host storage seal-backfill verify 2>&1 | tee -a "$LOG"; [ "${PIPESTATUS[0]}" -eq 0 ] || die "seal-backfill verify failed after restore"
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

log "=== SUMMARY: backup and restore drill passed in ${SECONDS}s; log $LOG; work folder $WORK"
exit 0
