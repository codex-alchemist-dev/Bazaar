#!/usr/bin/env bash
# Soak run on a clean managed Linux install (docs/design/34, "Soak runs"; runbook docs/runbooks/soak.md).
# Installs a managed instance with scripts/install/install-linux.sh (or reuses one), points its gateway at a scripted model (tests/Bazaar.Soak), and runs several agents
# against it for a long time: mentions that must be answered, board cards that must reach Review, cards the agents create and finish themselves. Part way through the
# script restarts the host (SIGTERM), kills the Postgres postmaster (SIGKILL) and kills the host (SIGKILL). It samples the host's memory, threads and descriptors and the
# database's connections, and writes one report: stalls, abandoned turns, lost wakes, growth, and what the host logged.
#
#   sudo scripts/soak/soak.sh [--minutes 120] [--agents 6] [--out DIR] [--prefix DIR] [--skip-install] [--skip-prereqs] [--keep-running] [--lease SECONDS] [--shipped-guards]
#                             [--slow-probability P] [--slow-seconds S] [--fail-probability P] [--no-faults]
#
# --lease sets Bazaar:Turns:LeaseSeconds (default: the shipped 120). The scripted model makes about 1 call in 250 take --slow-seconds (default 135, longer than that lease),
# and fails about 1 call in 100, so the lease and the gateway's retry path are exercised on purpose. --no-faults turns both off.
# Exit 0 = every probe finished; 1 = some probe stalled (the report says which); 2 = the soak could not run.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PREFIX="${BAZAAR_INSTALL_PREFIX:-/opt/bazaar}"
MINUTES=120; AGENTS=6; OUT=""; KEEP_RUNNING=0; SKIP_INSTALL=0; SKIP_PREREQS=0; LEASE=0; SHIPPED_GUARDS=0; SLOW_P=0.004; SLOW_S=135; FAIL_P=0.01
while [ $# -gt 0 ]; do
  case "$1" in
    --minutes) MINUTES="$2"; shift 2 ;;
    --agents) AGENTS="$2"; shift 2 ;;
    --out) OUT="$2"; shift 2 ;;
    --prefix) PREFIX="$2"; shift 2 ;;
    --lease) LEASE="$2"; shift 2 ;;
    --slow-probability) SLOW_P="$2"; shift 2 ;;
    --slow-seconds) SLOW_S="$2"; shift 2 ;;
    --fail-probability) FAIL_P="$2"; shift 2 ;;
    --no-faults) SLOW_P=0; FAIL_P=0; shift ;;
    --shipped-guards) SHIPPED_GUARDS=1; shift ;;
    --keep-running) KEEP_RUNNING=1; shift ;;
    --skip-install) SKIP_INSTALL=1; shift ;;
    --skip-prereqs) SKIP_PREREQS=1; shift ;;
    *) echo "unknown option: $1" >&2; exit 64 ;;
  esac
done
[ "$(id -u)" -eq 0 ] || { echo "run as root (sudo)." >&2; exit 64; }

DATA_ROOT="$PREFIX/data"; APP_DIR="$PREFIX/app"; BOOT_ROOT="$PREFIX/boot"; BUNDLE_ROOT="$PREFIX/pg"
STATUS_PORT="${BAZAAR_STATUS_PORT:-7390}"; STATUS="http://127.0.0.1:$STATUS_PORT"
MODEL_PORT="${SOAK_MODEL_PORT:-7391}"; DB_PORT="${BAZAAR_DB_PORT:-54320}"; SVC_USER=bazaar; PG_MAJOR=18
OWNER="50a40000-0000-4000-8000-0000000000ff"; TOKEN="soak-dev-token-$(openssl rand -hex 12)"; FREELLM_KEY="soak-freellm-$(openssl rand -hex 8)"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"; export PATH="$DOTNET_ROOT:$PATH"; export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
OUT="${OUT:-$ROOT/soak-$(date -u +%Y%m%dT%H%M%SZ)}"; mkdir -p "$OUT"; DRIVER_DIR="$OUT/driver"; HOST_LOG="$PREFIX/host.log"
EVENTS="$OUT/events.log"; : > "$EVENTS"
log() { printf '%s %s\n' "$(date -u +%FT%TZ)" "$*" | tee -a "$EVENTS"; }
die() { log "!!! $*"; exit 2; }

host_env=(
  "HOME=$PREFIX" "DOTNET_ROOT=$DOTNET_ROOT" "PATH=$DOTNET_ROOT:$PATH" "DOTNET_CLI_HOME=$PREFIX/dotnet-home" "DOTNET_CLI_TELEMETRY_OPTOUT=1" "DOTNET_NOLOGO=1"
  "Bazaar__Host__BootRoot=$BOOT_ROOT" "Bazaar__Host__DataRoot=$DATA_ROOT"
  "Bazaar__Database__Mode=Managed" "Bazaar__Database__BundleRoot=$BUNDLE_ROOT" "Bazaar__Database__DataRoot=$DATA_ROOT" "Bazaar__Database__Port=$DB_PORT"
  "Bazaar__Http__BlobRoot=$DATA_ROOT/blobs" "DOTNET_ENVIRONMENT=Development" "Bazaar__Host__DataVolume__DevOptOut=true" "Bazaar__SealedVault__MountRootAttested=true" "Bazaar__SealedGit__TempRoot=$DATA_ROOT/vault-mount/tmp"
  "Bazaar__Ops__DataDirectory=$DATA_ROOT/ops" "Bazaar__Kodo__DataDirectory=$DATA_ROOT/kodo"
  "SOAK_DEV_TOKEN=$TOKEN" "SOAK_FREELLM_KEY=$FREELLM_KEY"
)

host_pid() { pgrep -u "$SVC_USER" -f 'Bazaar.Server.Host.dll' | head -1; }
stop_host() {
  local pid; pid="$(host_pid)"; [ -z "$pid" ] && return 0
  kill "${1:--TERM}" "$pid" 2>/dev/null
  for _ in $(seq 1 90); do kill -0 "$pid" 2>/dev/null || break; sleep 1; done
  kill -0 "$pid" 2>/dev/null && { kill -9 "$pid" 2>/dev/null; sleep 1; }
  return 0
}
HOST_ARGS=()
start_host() {
  local mode="${1:-append}" i
  [ "$mode" = fresh ] && : > "$HOST_LOG"
  chown "$SVC_USER:$SVC_USER" "$HOST_LOG"
  echo "=== host start $(date -u +%FT%TZ)" >> "$HOST_LOG"
  ( cd "$APP_DIR"; nohup runuser -u "$SVC_USER" -- env "${host_env[@]}" dotnet Bazaar.Server.Host.dll --Bazaar:Host:Status:Port="$STATUS_PORT" "${HOST_ARGS[@]}" >>"$HOST_LOG" 2>&1 & )
  for i in $(seq 1 240); do
    [ "$(curl -sS -m 3 -o /dev/null -w '%{http_code}' "$STATUS/health/ready" 2>/dev/null)" = "200" ] && { echo "$i"; return 0; }
    [ -n "$(host_pid)" ] || { echo "exited"; return 1; }
    sleep 1
  done
  echo "timeout"; return 1
}

# ---- install ----
if [ "$SKIP_INSTALL" -eq 0 ]; then
  log "installing a clean managed instance"
  rm -rf "$PREFIX"; pkill -u "$SVC_USER" 2>/dev/null
  flags=(--development --keep-running --no-recovery-check --prefix "$PREFIX" --log "$OUT/install.log")
  [ "$SKIP_PREREQS" -eq 1 ] && flags+=(--skip-prereqs)
  bash "$ROOT/scripts/install/install-linux.sh" "${flags[@]}" >"$OUT/install.out" 2>&1 || { tail -n 20 "$OUT/install.log"; die "install-linux.sh failed (see $OUT/install.log)"; }
fi
[ -f "$APP_DIR/Bazaar.Server.Host.dll" ] || die "no install at $PREFIX"
stop_host

# ---- the driver and the host's configuration ----
log "building the soak driver"
dotnet build "$ROOT/tests/Bazaar.Soak/Bazaar.Soak.csproj" -c Release -o "$DRIVER_DIR" -v:q -nologo -clp:ErrorsOnly >"$OUT/driver-build.log" 2>&1 || { tail -n 20 "$OUT/driver-build.log"; die "driver build failed"; }
DRIVER=(dotnet "$DRIVER_DIR/Bazaar.Soak.dll")
mapfile -t HOST_ARGS < <("${DRIVER[@]}" host-args --agents "$AGENTS" --owner "$OWNER" --model-url "http://127.0.0.1:$MODEL_PORT/v1" --lease "$LEASE" --shipped-guards "$SHIPPED_GUARDS")

# The driver reads and writes rows (seed, cards, samples) with a trust line for the superuser on loopback. This is a soak-only edit of the managed cluster's pg_hba.conf
# (the soak runs on a throwaway install); the host's own role keeps its password rule.
HBA="$DATA_ROOT/pg/$PG_MAJOR/data/pg_hba.conf"
grep -q 'soak trust' "$HBA" || { { echo "host all bazaar_admin 127.0.0.1/32 trust # soak trust"; cat "$HBA"; } > "$HBA.new" && chown "$SVC_USER" "$HBA.new" && chmod 600 "$HBA.new" && mv "$HBA.new" "$HBA"; }
DB_CONN="Host=127.0.0.1;Port=$DB_PORT;Username=bazaar_admin;Database=postgres;Include Error Detail=true"

log "starting the host"
r="$(start_host fresh)" || { tail -n 30 "$HOST_LOG"; die "the host did not become ready: $r"; }
log "host ready after ${r}s; pid $(host_pid)"
grep -q "soak trust" "$HBA" || log "NOTE: the host rewrote pg_hba.conf at start; the soak driver may not connect"

# ---- the load ----
log "starting the driver: $AGENTS agents, $MINUTES minutes, lease ${LEASE:-default}"
SOAK_START=$(date +%s)
"${DRIVER[@]}" run --ws "ws://127.0.0.1:$STATUS_PORT/ws" --token "$TOKEN" --db "$DB_CONN" --agents "$AGENTS" --owner "$OWNER" --minutes "$MINUTES" --out "$OUT" \
  --model-port "$MODEL_PORT" --slow-probability "$SLOW_P" --slow-seconds "$SLOW_S" --fail-probability "$FAIL_P" >"$OUT/driver.log" 2>&1 &
DRIVER_PID=$!

# ---- samples of the host process and the cluster ----
sample_loop() {
  echo "time,host_pid,rss_kb,threads,fds,pg_backends,pg_bazaar_host,host_log_lines" > "$OUT/process-metrics.csv"
  while kill -0 "$DRIVER_PID" 2>/dev/null; do
    local pid rss thr fds be bh
    pid="$(host_pid)"
    if [ -n "$pid" ] && [ -d "/proc/$pid" ]; then
      rss="$(awk '/VmRSS/{print $2}' "/proc/$pid/status" 2>/dev/null)"; thr="$(awk '/Threads/{print $2}' "/proc/$pid/status" 2>/dev/null)"; fds="$(ls "/proc/$pid/fd" 2>/dev/null | wc -l)"
    else rss=""; thr=""; fds=""; fi
    be="$(ps -eo args | grep -c '^postgres: ')"; bh="$(ps -eo args | grep -c '^postgres: .*bazaar_host')"
    echo "$(date -u +%FT%TZ),${pid:-},${rss:-},${thr:-},${fds:-},$be,$bh,$(wc -l < "$HOST_LOG")" >> "$OUT/process-metrics.csv"
    sleep 15
  done
}
sample_loop &
SAMPLER_PID=$!

# ---- the faults, at fixed fractions of the run ----
TOTAL=$((MINUTES*60))
wait_until() { local t=$1; while kill -0 "$DRIVER_PID" 2>/dev/null && [ $(( $(date +%s) - SOAK_START )) -lt "$t" ]; do sleep 2; done; kill -0 "$DRIVER_PID" 2>/dev/null; }
fault_restart() {
  log "FAULT host restart (SIGTERM)"; local t0; t0=$(date +%s); stop_host -TERM; log "host stopped after $(( $(date +%s) - t0 ))s"
  r="$(start_host)"; log "host restarted: ready after ${r}s (down $(( $(date +%s) - t0 ))s in all)"
}
fault_pgkill() {
  local pidfile="$DATA_ROOT/pg/$PG_MAJOR/data/postmaster.pid" old new t0; old="$(head -1 "$pidfile" 2>/dev/null)"; t0=$(date +%s)
  log "FAULT kill the postmaster (SIGKILL), pid $old"; kill -9 "$old" 2>/dev/null
  for i in $(seq 1 180); do
    sleep 1; new="$(head -1 "$pidfile" 2>/dev/null)"
    if [ -n "$new" ] && [ "$new" != "$old" ] && kill -0 "$new" 2>/dev/null && [ "$(curl -sS -m 5 -o /dev/null -w '%{http_code}' "$STATUS/health/ready" 2>/dev/null)" = "200" ]; then
      log "postgres back (pid $new) and host ready after ~${i}s"; return 0
    fi
  done
  log "!!! the host did not bring postgres back within 180 s"
}
fault_hostkill() {
  log "FAULT kill the host (SIGKILL)"; local t0; t0=$(date +%s); stop_host -KILL
  # the managed cluster is the host's child; a killed host leaves it running or takes it down, either way the next start must cope
  r="$(start_host)"; log "host started after a kill: ready after ${r}s (down $(( $(date +%s) - t0 ))s in all)"
}
( wait_until $((TOTAL*25/100)) && fault_restart
  wait_until $((TOTAL*50/100)) && fault_pgkill
  wait_until $((TOTAL*75/100)) && fault_hostkill ) &
FAULTS_PID=$!

wait "$DRIVER_PID"; DRIVER_RC=$?
kill "$SAMPLER_PID" 2>/dev/null; wait "$FAULTS_PID" 2>/dev/null
log "driver exited with $DRIVER_RC after $(( $(date +%s) - SOAK_START ))s"

# ---- the report ----
{
  echo "# Soak report"
  echo; echo "Run: $(date -u +%FT%TZ), $AGENTS agents, $MINUTES minutes, lease ${LEASE:-default} (0 = shipped), commit $(git -C "$ROOT" rev-parse --short HEAD)"
  echo; echo "## Events"; echo '```'; cat "$EVENTS"; echo '```'
  echo; echo "## Driver summary"; echo '```'; cat "$OUT/summary.txt" 2>/dev/null || echo "(no summary: the driver did not finish)"; echo '```'
  echo; echo "## Host process growth (first, middle, last sample)"; echo '```'
  head -2 "$OUT/process-metrics.csv" | tail -1; awk -F, 'NR>1{n++; l[n]=$0} END{if(n){print l[1]; print l[int((n+1)/2)]; print l[n]}}' "$OUT/process-metrics.csv"
  echo "peak rss_kb $(awk -F, 'NR>1 && $3+0>m{m=$3+0} END{print m}' "$OUT/process-metrics.csv"), peak threads $(awk -F, 'NR>1 && $4+0>m{m=$4+0} END{print m}' "$OUT/process-metrics.csv"), peak fds $(awk -F, 'NR>1 && $5+0>m{m=$5+0} END{print m}' "$OUT/process-metrics.csv"), peak backends $(awk -F, 'NR>1 && $6+0>m{m=$6+0} END{print m}' "$OUT/process-metrics.csv")"
  echo '```'
  echo; echo "## What the host logged (level warn and above, grouped)"; echo '```'
  grep -E '^(warn|fail|crit)' "$HOST_LOG" | sed -E 's/[0-9a-f]{8}-[0-9a-f-]{27}/<id>/g; s/[0-9]+/N/g' | sort | uniq -c | sort -rn | head -40
  echo '```'
} > "$OUT/REPORT.md"
cp "$HOST_LOG" "$OUT/host.log" 2>/dev/null
log "report: $OUT/REPORT.md"
[ "$KEEP_RUNNING" -eq 1 ] || stop_host
[ "$DRIVER_RC" -eq 0 ] && exit 0 || exit 1
