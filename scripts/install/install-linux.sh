#!/usr/bin/env bash
# Clean-machine install of Bazaar.Server.Host on Linux, non-interactive, fully logged (doc 03, doc 37, doc 42 section 6.8, doc 45, doc 63).
# Starts from a bare Ubuntu or Debian machine: installs the PostgreSQL 18 and pgvector binaries and the .NET SDK from global.json,
# creates the `bazaar` service account (PostgreSQL refuses to run as root), publishes the host, runs `storage bootstrap` (volume, KEK and the
# managed cluster with its sealed password), `migrate`, starts the host, submits a setup plan through the provisioning API, runs the smoke
# checks and a kill-postgres recovery check. The host runs its own private PostgreSQL (Bazaar:Database:Mode=Managed): the script creates no
# database, role or system cluster. Every step is timed and logged; secrets are never put in files by this script, and are masked in the log.
#
#   sudo scripts/install/install-linux.sh --development [--prefix DIR] [--log FILE] [--skip-prereqs] [--keep-running] [--wal-archive DIR] [--no-recovery-check]
#                                         [--pg-major 18|19] [--extra-pg-major N]
#                                         [--host-arg --Key:Path=value]... [--host-env NAME=value]... [--plan-settings JSON]
#
# --host-env adds one environment variable (a secret reference such as env:NAME needs the variable). --host-arg adds one command-line configuration key to every host start of the install (enable an optional module with --Cdax:Modules:<id>:Enabled=true, or point
# the gateway at a stub); repeat it per key. --plan-settings is a JSON object that becomes the plan's `settings` (for example the coding.* and team.* keys of
# doc 45 section 1.15a, which exist only while their modules are enabled). Both are for CI, contributors and the proof scripts under scripts/proof.
#
# --pg-major picks the PostgreSQL major the install runs (default 18; 19 is GA, doc 33 "Upgrading to PostgreSQL 19"). --extra-pg-major also installs and links
# a second major's binaries in the bundle without running it: the target of `db upgrade --to N` (scripts/drill/pg-upgrade-drill.sh).
#
# --development selects the dev-plain data volume with DOTNET_ENVIRONMENT=Development (doc 63 section 8), for CI and contributors. A production
# volume (luks2, needs cryptsetup and the privileged volume unit, doc 63 section 4) is not covered by this script yet, so without --development it stops.
#
# Exit 0 = every required check passed. Non-zero = the first failed step (the log says which).
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PREFIX="${BAZAAR_INSTALL_PREFIX:-/opt/bazaar}"
LOG="${BAZAAR_INSTALL_LOG:-$ROOT/install-$(date -u +%Y%m%dT%H%M%SZ).log}"
SKIP_PREREQS=0; KEEP_RUNNING=0; DEVELOPMENT=0; RECOVERY_CHECK=1; PG_MAJOR=18; EXTRA_PG_MAJORS=(); EXTRA_HOST_ARGS=(); EXTRA_HOST_ENV=(); PLAN_SETTINGS='{}'; WAL_ARCHIVE=""
while [ $# -gt 0 ]; do
  case "$1" in
    --development) DEVELOPMENT=1; shift ;;
    --no-recovery-check) RECOVERY_CHECK=0; shift ;;
    --pg-major) PG_MAJOR="$2"; shift 2 ;;
    --extra-pg-major) EXTRA_PG_MAJORS+=("$2"); shift 2 ;;
    --prefix) PREFIX="$2"; shift 2 ;;
    --log) LOG="$2"; shift 2 ;;
    --skip-prereqs) SKIP_PREREQS=1; shift ;;
    --host-arg) EXTRA_HOST_ARGS+=("$2"); shift 2 ;;
    --host-env) EXTRA_HOST_ENV+=("$2"); shift 2 ;;
    --wal-archive) WAL_ARCHIVE="$2"; shift 2 ;;
    --plan-settings) PLAN_SETTINGS="$2"; shift 2 ;;
    --keep-running) KEEP_RUNNING=1; shift ;;
    *) echo "unknown option: $1" >&2; exit 64 ;;
  esac
done

DATA_ROOT="$PREFIX/data"; APP_DIR="$PREFIX/app"; BOOT_ROOT="$PREFIX/boot"; BUNDLE_ROOT="$PREFIX/pg"
STATUS_PORT="${BAZAAR_STATUS_PORT:-7390}"; STATUS="http://127.0.0.1:$STATUS_PORT"
DB_PORT="${BAZAAR_DB_PORT:-54320}"; SVC_USER=bazaar
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"; export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

mkdir -p "$(dirname "$LOG")"; : > "$LOG"
SECRET_VALUES=()
mask() { local s="$1" v; for v in "${SECRET_VALUES[@]}"; do [ -n "$v" ] && s="${s//"$v"/***}"; done; printf '%s' "$s"; }
log() { printf '%s %s\n' "$(date -u +%FT%TZ)" "$(mask "$*")" | tee -a "$LOG"; }
# Runs a command, logs its output line by line (masked) and its exit code.
run() { log "\$ $*"; local out rc; out="$("$@" 2>&1)"; rc=$?; [ -n "$out" ] && while IFS= read -r l; do log "  $l"; done <<<"$out"; log "  exit=$rc"; return $rc; }
STEP=0; FAILED=""
step() { STEP=$((STEP+1)); STEP_NAME="$1"; STEP_T0=$SECONDS; log "=== step $STEP: $1"; }
ok() { log "--- ok: $STEP_NAME ($((SECONDS-STEP_T0))s)"; }
die() { log "!!! FAILED at step $STEP ($STEP_NAME): $*"; log "log: $LOG"; exit 1; }

step "preflight"
[ "$(id -u)" -eq 0 ] || die "run as root (sudo): the script installs packages, creates the $SVC_USER account and $PREFIX."
. /etc/os-release 2>/dev/null || true
log "os=${PRETTY_NAME:-unknown} kernel=$(uname -r) arch=$(uname -m) cpus=$(nproc) mem_mb=$(awk '/MemTotal/{print int($2/1024)}' /proc/meminfo)"
log "disk_free_mb=$(df -Pm / | awk 'NR==2{print $4}') repo=$ROOT commit=$(git -C "$ROOT" rev-parse --short HEAD 2>/dev/null || echo unknown)"
case "${ID:-}" in ubuntu|debian) ;; *) die "only Debian and Ubuntu are covered by this script (found '${ID:-unknown}')." ;; esac
[ "$(df -Pm / | awk 'NR==2{print $4}')" -gt 4000 ] || die "need at least 4 GB free."
[ "$DEVELOPMENT" -eq 1 ] || die "a production install needs the luks2 data volume and the privileged volume unit (doc 63 section 4), which this script does not set up yet. Pass --development for a dev-plain volume (CI, contributors)."
ok

step "prerequisites (PostgreSQL $PG_MAJOR + pgvector binaries, .NET SDK)"
if [ "$SKIP_PREREQS" -eq 0 ]; then
  export DEBIAN_FRONTEND=noninteractive
  run apt-get update -qq || die "apt-get update"
  run apt-get install -y -qq curl ca-certificates gnupg openssl lsb-release python3 postgresql-common || die "base packages"
  # The host runs its own private cluster, so the package must not create a system one (doc 42 section 6.8).
  if [ -f /etc/postgresql-common/createcluster.conf ]; then
    sed -i 's/^#\?create_main_cluster.*/create_main_cluster = false/' /etc/postgresql-common/createcluster.conf
  fi
  if ! apt-cache policy "postgresql-$PG_MAJOR" 2>/dev/null | grep -q Candidate:.*[0-9]; then
    run install -d /usr/share/postgresql-common/pgdg || die "pgdg dir"
    run curl -fsS -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc https://www.postgresql.org/media/keys/ACCC4CF8.asc || die "pgdg key"
    echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt $(lsb_release -cs)-pgdg main" > /etc/apt/sources.list.d/pgdg.list
    run apt-get update -qq || die "apt-get update (pgdg)"
  fi
  for m in "$PG_MAJOR" "${EXTRA_PG_MAJORS[@]}"; do
    run apt-get install -y -qq "postgresql-$m" "postgresql-$m-pgvector" || die "postgresql-$m"
  done
  SDK_VERSION="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["sdk"]["version"])' "$ROOT/global.json")"
  if ! "$DOTNET_ROOT/dotnet" --list-sdks 2>/dev/null | grep -q "^${SDK_VERSION%.*}"; then
    run curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh || die "dotnet-install.sh"
    run bash /tmp/dotnet-install.sh --version "$SDK_VERSION" --install-dir "$DOTNET_ROOT" || die ".NET SDK $SDK_VERSION"
  fi
else
  log "skipped (--skip-prereqs)"
fi
run dotnet --version || die "dotnet not on PATH"
PG_HOME="/usr/lib/postgresql/$PG_MAJOR"; [ -x "$PG_HOME/bin/postgres" ] || die "PostgreSQL $PG_MAJOR binaries not found in $PG_HOME"
ok

step "service account and layout"
id "$SVC_USER" >/dev/null 2>&1 || run useradd --system --home-dir "$PREFIX" --shell /usr/sbin/nologin "$SVC_USER" || die "useradd"
install -d -m 755 "$PREFIX"
install -d -o "$SVC_USER" -g "$SVC_USER" -m 700 "$BOOT_ROOT" "$DATA_ROOT" "$PREFIX/dotnet-home"
# The bundle layout is {root}/{major}/bin: link the distribution's PostgreSQL folder in as the major. A shipped package carries its own bundle (doc 42 section 6).
install -d -m 755 "$BUNDLE_ROOT"; ln -sfn "$PG_HOME" "$BUNDLE_ROOT/$PG_MAJOR"
[ -f "$BUNDLE_ROOT/$PG_MAJOR/bin/initdb" ] || die "bundle link $BUNDLE_ROOT/$PG_MAJOR does not hold bin/initdb"
for m in "${EXTRA_PG_MAJORS[@]}"; do
  [ -x "/usr/lib/postgresql/$m/bin/postgres" ] || die "PostgreSQL $m binaries not found in /usr/lib/postgresql/$m"
  ln -sfn "/usr/lib/postgresql/$m" "$BUNDLE_ROOT/$m"
  [ -f "$BUNDLE_ROOT/$m/bin/pg_upgrade" ] || die "bundle link $BUNDLE_ROOT/$m does not hold bin/pg_upgrade"
done
# The service account must be able to read the SDK it runs with when the SDK sits in a private home folder.
case "$DOTNET_ROOT" in /root/*) chmod o+x /root; chmod -R o+rX "$DOTNET_ROOT" ;; esac
ok

step "publish Bazaar.Server.Host"
# A first publish right after a fresh SDK install failed once with no output; one retry (with the output kept) covers it.
run dotnet publish "$ROOT/src/Bazaar.Server.Host/Bazaar.Server.Host.csproj" -c Release --self-contained false -o "$APP_DIR" -v:m -nologo "-clp:ErrorsOnly;Summary" \
  || run dotnet publish "$ROOT/src/Bazaar.Server.Host/Bazaar.Server.Host.csproj" -c Release --self-contained false -o "$APP_DIR" -v:m -nologo "-clp:ErrorsOnly;Summary" || die "dotnet publish"
[ -f "$APP_DIR/Bazaar.Server.Host.dll" ] || die "publish produced no Bazaar.Server.Host.dll"
chmod -R a+rX "$APP_DIR"
ok

# The host and every command run as the service account with this environment. No secret is in it: the database password is generated by
# `storage bootstrap` and kept sealed under the KEK (doc 42 section 6.8).
host_env=(
  "HOME=$PREFIX" "DOTNET_ROOT=$DOTNET_ROOT" "PATH=$DOTNET_ROOT:$PATH" "DOTNET_CLI_HOME=$PREFIX/dotnet-home" "DOTNET_CLI_TELEMETRY_OPTOUT=1" "DOTNET_NOLOGO=1"
  "Bazaar__Host__BootRoot=$BOOT_ROOT" "Bazaar__Host__DataRoot=$DATA_ROOT"
  "Bazaar__Database__Mode=Managed" "Bazaar__Database__Major=$PG_MAJOR" "Bazaar__Database__BundleRoot=$BUNDLE_ROOT" "Bazaar__Database__DataRoot=$DATA_ROOT" "Bazaar__Database__Port=$DB_PORT"
  # The blob store would otherwise default to the service account's per-user folder, which a system account does not have; the data root is the encrypted volume (doc 63).
  "Bazaar__Http__BlobRoot=$DATA_ROOT/blobs"
  # The status file and the Kodo snapshot default to the machine-wide application data folder (doc 58), which the service account cannot write; the documented DataDirectory settings put them in the data root.
  "Bazaar__Ops__DataDirectory=$DATA_ROOT/ops" "Bazaar__Kodo__DataDirectory=$DATA_ROOT/kodo"
  "DOTNET_ENVIRONMENT=Development"
  # The Vault is always sealed (doc 61) and setup puts it inside <data root>/vault-mount. A development volume is not encrypted, so the
  # install attests that mount root itself, and the data volume takes its Development-only opt-out (doc 63 section 8).
  "Bazaar__Host__DataVolume__DevOptOut=true" "Bazaar__SealedVault__MountRootAttested=true" "Bazaar__SealedGit__TempRoot=$DATA_ROOT/vault-mount/tmp"
  # A development volume's host config carries no sign-in section (only a production volume gets the loopback default, doc 32 section 4),
  # so the install names the same loopback pair itself. The bootstrap principal is not named: the host takes the owner row setup creates.
  "signin__enabled=true" "signin__rpId=localhost" "signin__webauthn__origins=http://localhost:$STATUS_PORT"
)
# The one-shot commands (storage bootstrap, migrate) read only the environment, and a setup plan that names a key of an optional module is invalid to them
# unless that module is enabled there too (the bootstrap then silently creates nothing), so every --host-arg is also an environment value.
# Opt-in write-ahead log archive of the managed cluster (doc 33, "Live WAL archive" [PROPOSED]): the host passes these to PostgreSQL, whose
# archive_command is the host's own wal-archive command (it inherits this environment). Off unless the operator names an archive folder; put it on another disk.
if [ -n "$WAL_ARCHIVE" ]; then
  install -d -m 700 -o bazaar -g bazaar "$WAL_ARCHIVE"
  host_env+=("Bazaar__Database__ServerSettings__archive_mode=on" "Bazaar__Database__ServerSettings__archive_timeout=15min"
    "Bazaar__Database__ServerSettings__archive_command=$DOTNET_ROOT/dotnet $APP_DIR/Bazaar.Server.Host.dll wal-archive --source \"%p\" --name \"%f\" --to $WAL_ARCHIVE")
fi
host_env+=("${EXTRA_HOST_ENV[@]}")
for kv in "${EXTRA_HOST_ARGS[@]}"; do kv="${kv#--}"; k="${kv%%=*}"; host_env+=("${k//:/__}=${kv#*=}"); done
as_svc() { runuser -u "$SVC_USER" -- env "${host_env[@]}" "$@"; }

PLAN="$PREFIX/bazaar-setup.json"
cat > "$PLAN" <<JSON
{
  "schemaVersion": 1,
  "install": { "companyName": "Clean Install Co", "companySlug": "clean-install-co", "locale": "en", "timezone": "UTC", "releaseChannel": "beta", "updatePolicy": { "security": "automatic", "other": "manual" } },
  "database": { "postgresMajor": $PG_MAJOR, "dataRoot": "$DATA_ROOT" },
  "storage": { "instanceClass": "development", "volume": { "provider": "dev-plain" } },
  "custody": { "kekProvider": "file", "kekRef": "file:$BOOT_ROOT/keys/kek.bin", "identityKek": "file" },
  "owner": { "displayName": "Owner", "requireSecondFactor": false, "recovery": { "printedCodes": false, "backupOwners": [] } },
  "privacy": { "profile": "private" },
  "backups": { "acknowledgeNoTarget": true },
  "models": { "sources": [], "defaultPreset": "free-lane" },
  "email": { "enabled": false },
  "scamMailProtocol": { "enabled": false },
  "company": { "source": "template:starter@1.0.0" },
  "modules": [],
  "network": { "statusBind": "loopback", "statusPort": $STATUS_PORT },
  "settings": {}
}
JSON
chown "$SVC_USER:$SVC_USER" "$PLAN"
log "plan written to $PLAN (references only, no secret values)"

step "storage bootstrap: volume, KEK, managed cluster and sealed password (doc 63 section 10)"
run as_svc dotnet "$APP_DIR/Bazaar.Server.Host.dll" storage bootstrap --setup-plan "$PLAN" || die "storage bootstrap"
[ -s "$DATA_ROOT/secrets/managed-postgres-superuser.sealed" ] || die "storage bootstrap left no sealed database password"
ok

# `storage bootstrap` validates the plan against the settings catalogue of its own process, which knows no optional module's keys, and then silently creates
# nothing for a plan that names one. So the plan above carries no settings for it; the settings (validated by the host, where the modules are enabled) go in now.
if [ "$PLAN_SETTINGS" != "{}" ]; then
  python3 -c 'import json,sys; p=json.load(open(sys.argv[1])); p["settings"]=json.loads(sys.argv[2]); json.dump(p,open(sys.argv[1],"w"),indent=2)' "$PLAN" "$PLAN_SETTINGS" || die "could not add the plan settings"
  log "plan settings added: $PLAN_SETTINGS"
fi

step "migrate the schema"
run as_svc dotnet "$APP_DIR/Bazaar.Server.Host.dll" migrate || die "migrate"
ok

HOST_ARGS=("--Bazaar:Host:Status:Port=$STATUS_PORT" "${EXTRA_HOST_ARGS[@]}")
HOST_LOG="$PREFIX/host.log"; HOST_PID=""
stop_host() {
  [ -n "$HOST_PID" ] || return 0
  kill "$HOST_PID" 2>/dev/null
  for _ in $(seq 1 60); do kill -0 "$HOST_PID" 2>/dev/null || break; sleep 1; done   # the host is not our child; poll until it is gone
  HOST_PID=""
}
trap '[ "$KEEP_RUNNING" -eq 1 ] || stop_host' EXIT
# Starts the host, waits for /health/live, and leaves the one-time bootstrap code (printed at start while no owner exists) in $CODE.
start_host() {
  local attempt ready
  for attempt in 1 2 3 4 5 6; do
    [ -s "$HOST_LOG" ] && { echo "=== previous host process"; cat "$HOST_LOG"; } >> "$PREFIX/host.history.log"   # a restart must not erase what the earlier process logged (setup apply runs in one)
    : > "$HOST_LOG"; chown "$SVC_USER:$SVC_USER" "$HOST_LOG"
    ( cd "$APP_DIR"; nohup runuser -u "$SVC_USER" -- env "${host_env[@]}" dotnet Bazaar.Server.Host.dll "${HOST_ARGS[@]}" >"$HOST_LOG" 2>&1 & echo $! > "$PREFIX/host.pid" )
    sleep 1
    HOST_PID="$(pgrep -u "$SVC_USER" -f 'Bazaar.Server.Host.dll' | head -1)"; [ -n "$HOST_PID" ] || HOST_PID="$(cat "$PREFIX/host.pid")"
    log "host pid=$HOST_PID (attempt $attempt), output in $HOST_LOG"
    # Ready = still running, answers /health/live, and (while no owner exists) has printed its one-time bootstrap code. The listener comes
    # up before the startup sequence finishes, so a host that then exits on the instance lock must not count as ready.
    ready=0; CODE=""
    for i in $(seq 1 120); do
      kill -0 "$HOST_PID" 2>/dev/null || break
      CODE="$(grep -o 'X-Bazaar-Bootstrap-Code header): [A-Za-z0-9_-]*' "$HOST_LOG" | awk '{print $NF}' | head -1)"
      if curl -fsS -m 2 "$STATUS/health/live" >/dev/null 2>&1 && { [ -n "$CODE" ] || [ "$i" -ge 25 ]; }; then ready=1; break; fi
      sleep 1
    done
    kill -0 "$HOST_PID" 2>/dev/null || ready=0
    [ "$ready" -eq 1 ] && break
    # A restart can race the previous process's database session: the instance lock is released a moment later. Retry that case only.
    if grep -q "instance lock" "$HOST_LOG" 2>/dev/null && [ "$attempt" -lt 6 ]; then log "instance lock still held by the previous process; retrying in 3 s"; HOST_PID=""; sleep 3; continue; fi
    log "host output:"; tail -n 40 "$HOST_LOG" | while IFS= read -r l; do log "  $(mask "$l")"; done
    die "the host did not become live"
  done
  [ -n "$CODE" ] && SECRET_VALUES+=("$CODE")
  return 0
}
step "start the host"
start_host
ok

step "non-interactive setup through the provisioning API (doc 45 section 1.5 and 1.9)"
# The bootstrap code is single use (doc 45 section 1.9: it is consumed by the first admitted call). A scripted install needs two calls
# (validate to get the plan hash, then apply), so the host is restarted between them; a restart mints a new code while no owner exists.
if [ -z "$CODE" ]; then
  log "no bootstrap code printed (an owner may already exist); setup API calls skipped"
  SETUP_RESULT="skipped"
else
  api() { curl -sS -m 120 -o "$PREFIX/api.out" -w '%{http_code}' -X "$1" -H "X-Bazaar-Bootstrap-Code: $CODE" -H 'Content-Type: application/json' "${@:3}" "$STATUS$2"; }
  VAL_CODE="$(api POST /setup/plans --data-binary @"$PLAN")"
  log "POST /setup/plans -> HTTP $VAL_CODE: $(head -c 700 "$PREFIX/api.out")"
  HASH="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1])).get("planHash") or "")' "$PREFIX/api.out" 2>/dev/null)"
  if [ "$VAL_CODE" = "200" ] && [ -n "$HASH" ]; then
    log "plan is valid, hash $HASH; restarting the host for a fresh bootstrap code"
    stop_host; start_host
    [ -n "$CODE" ] || die "no bootstrap code after the restart"
    APPLY_CODE="$(api POST "/setup/plans/$HASH/apply" --data-binary @"$PLAN")"
    log "POST /setup/plans/$HASH/apply -> HTTP $APPLY_CODE: $(head -c 700 "$PREFIX/api.out")"
    SETUP_RESULT="valid, apply HTTP $APPLY_CODE"
    [ "$APPLY_CODE" = "200" ] || log "NOTE: apply did not complete (HTTP $APPLY_CODE); the response above says which step stopped it"
  else
    SETUP_RESULT="validate HTTP $VAL_CODE"
    die "the setup plan was not accepted: $SETUP_RESULT"
  fi
fi
ok

step "restart after setup (the configuration setup wrote must start again)"
# Setup writes configuration files (the default Vault, the custody references). A host that only started before them proves nothing about a restart.
stop_host; start_host
ok

step "owner sign-in bootstrap (doc 32 section 4: the code is for the owner row setup made)"
# After setup the host resolves the owner row itself (no signin:webauthn:bootstrapPrincipalId is written) and prints a one-time passkey code.
if [ "$SETUP_RESULT" = "skipped" ]; then
  log "setup skipped, so there is no owner row; sign-in bootstrap check skipped"
else
  SIGNIN_CODE="$(grep -A1 'sign-in bootstrap: one-time code' "$HOST_LOG" | tail -1 | tr -d ' \r')"
  [ -n "$SIGNIN_CODE" ] || die "the host printed no sign-in bootstrap code after setup created the owner"
  SECRET_VALUES+=("$SIGNIN_CODE")
  SIGNIN_PRINCIPAL="$(grep -o 'for principal [0-9a-f-]*' "$HOST_LOG" | head -1 | awk '{print $3}')"
  log "sign-in bootstrap code printed for principal $SIGNIN_PRINCIPAL"
  SIGNIN_HTTP="$(curl -sS -m 10 -o "$PREFIX/signin.out" -w '%{http_code}' -X POST -H 'Content-Type: application/json' -H "Origin: http://localhost:$STATUS_PORT" \
    --data "{\"bootstrapCode\":\"$SIGNIN_CODE\",\"label\":\"install check\"}" "$STATUS/signin/register/begin")"
  log "POST /signin/register/begin -> HTTP $SIGNIN_HTTP $(head -c 160 "$PREFIX/signin.out" | tr '\n' ' ')"
  [ "$SIGNIN_HTTP" = "200" ] || die "the owner's bootstrap code was refused (HTTP $SIGNIN_HTTP); passkey sign-in cannot start on this install"
  grep -q "\"id\":\"$SIGNIN_PRINCIPAL\"\|$SIGNIN_PRINCIPAL" "$PREFIX/signin.out" 2>/dev/null || log "NOTE: creation options do not echo the principal id (expected: the user handle is opaque)"
fi
ok

step "smoke checks"
FAIL=0
check() { local name="$1" url="$2" code; code="$(curl -sS -m 10 -o "$PREFIX/smoke.tmp" -w '%{http_code}' "$url" 2>&1)"; log "$name: HTTP $code $(head -c 400 "$PREFIX/smoke.tmp" | tr '\n' ' ')"; [ "$code" = "200" ] || { log "CHECK FAILED: $name"; FAIL=1; }; }
check "health/live" "$STATUS/health/live"
check "health/ready" "$STATUS/health/ready"
check "status" "$STATUS/status"
log "host log lines: $(grep -c . "$HOST_LOG")"
[ "$FAIL" -eq 0 ] || die "one or more smoke checks failed"
ok

if [ "$RECOVERY_CHECK" -eq 1 ]; then
  step "kill-postgres recovery check (doc 42 section 6.2: crash restart with backoff)"
  PG_PID_FILE="$DATA_ROOT/pg/$PG_MAJOR/data/postmaster.pid"
  PG_PID="$(head -1 "$PG_PID_FILE" 2>/dev/null)"
  [ -n "$PG_PID" ] && kill -0 "$PG_PID" 2>/dev/null || die "no running postmaster found through $PG_PID_FILE"
  log "killing postmaster pid=$PG_PID with SIGKILL"
  kill -9 "$PG_PID"
  NEW_PID=""; RECOVERED=0
  for i in $(seq 1 90); do
    sleep 1
    NEW_PID="$(head -1 "$PG_PID_FILE" 2>/dev/null)"
    if [ -n "$NEW_PID" ] && [ "$NEW_PID" != "$PG_PID" ] && kill -0 "$NEW_PID" 2>/dev/null && [ "$(curl -sS -m 5 -o /dev/null -w '%{http_code}' "$STATUS/health/ready" 2>/dev/null)" = "200" ]; then RECOVERED=1; break; fi
  done
  log "recovery: old pid $PG_PID, new pid ${NEW_PID:-none}, ready again after ~${i}s: $RECOVERED"
  [ "$RECOVERED" -eq 1 ] || { tail -n 30 "$HOST_LOG" | while IFS= read -r l; do log "  $(mask "$l")"; done; die "the host did not bring PostgreSQL back after a kill"; }
  check "health/ready after recovery" "$STATUS/health/ready"
  [ "$FAIL" -eq 0 ] || die "the host is not ready after the recovery"
  ok
fi

log "=== SUMMARY: install ok in ${SECONDS}s; setup: ${SETUP_RESULT:-n/a}; host log $HOST_LOG; install log $LOG"
exit 0
