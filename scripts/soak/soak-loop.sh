#!/usr/bin/env bash
# Work-loop soak (soak v2): a clean managed Linux install with the team setup (intake + work loop + coding), three active roadmap objectives, a compressed work schedule
# (several shifts and rests per hour), the shipped loop guards, scripted coding turns in the process guest, and host and Postgres kills. It measures whether the team keeps
# working unsupervised: cards the planning round made, claimed, taken to Review; stalls revived or reassigned; turns started off shift; handover notes; guard trips; growth.
# Docs section this implements: docs/design/34 "Work-loop soak" (PROPOSED), runbook docs/runbooks/soak-loop.md. Not for a machine that holds a real install: it wipes /opt/bazaar.
#
#   sudo scripts/soak/soak-loop.sh [--minutes 360] [--out DIR] [--cycle-minutes 30] [--work-minutes 20] [--fault-every-minutes 40] [--no-faults] [--skip-install]
#                                  [--planning-every 00:10:00] [--accept-after-minutes 3] [--stall-probability 0.15] [--zombie-probability 0.03]
# Exit 0 = the run finished; 2 = it could not run. The verdict is in $OUT/REPORT.md.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PREFIX=/opt/bazaar; MINUTES=360; OUT=""; CYCLE=30; WORK=20; STAGGER=5; FAULT_EVERY=40; FAULTS=1; SKIP_INSTALL=0; PLAN_EVERY=00:10:00; ACCEPT=3; STALL_P=0.15; ZOMBIE_P=0.03
while [ $# -gt 0 ]; do
  case "$1" in
    --minutes) MINUTES="$2"; shift 2 ;;
    --out) OUT="$2"; shift 2 ;;
    --cycle-minutes) CYCLE="$2"; shift 2 ;;
    --work-minutes) WORK="$2"; shift 2 ;;
    --fault-every-minutes) FAULT_EVERY="$2"; shift 2 ;;
    --no-faults) FAULTS=0; shift ;;
    --skip-install) SKIP_INSTALL=1; shift ;;
    --planning-every) PLAN_EVERY="$2"; shift 2 ;;
    --accept-after-minutes) ACCEPT="$2"; shift 2 ;;
    --stall-probability) STALL_P="$2"; shift 2 ;;
    --zombie-probability) ZOMBIE_P="$2"; shift 2 ;;
    *) echo "unknown option: $1" >&2; exit 64 ;;
  esac
done
[ "$(id -u)" -eq 0 ] || { echo "run as root (sudo)." >&2; exit 64; }
OUT="${OUT:-/var/tmp/soak-loop-$(date -u +%Y%m%dT%H%M%SZ)}"; mkdir -p "$OUT"
STATUS_PORT=7390; STATUS="http://127.0.0.1:$STATUS_PORT"; MODEL_PORT=7391; DB_PORT=54320; PG_MAJOR=18
KEY=loop-key-123; DEV_TOKEN=loop-dev-token
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}" PATH="${DOTNET_ROOT:-$HOME/.dotnet}:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_USE_MSBUILD_SERVER=0
DB="Host=127.0.0.1;Port=$DB_PORT;Username=bazaar_admin;Database=postgres"
PSQL=(psql -h 127.0.0.1 -p "$DB_PORT" -U bazaar_admin postgres -At)
EVENTS="$OUT/events.log"; : > "$EVENTS"; HOST_LOG="$PREFIX/host.log"
log() { printf '%s %s\n' "$(date -u +%FT%TZ)" "$*" | tee -a "$EVENTS"; }
die() { log "!!! $*"; exit 2; }
host_pid() { pgrep -u bazaar -f 'Bazaar.Server.Host.dll' 2>/dev/null | head -1; }
stop_host() {
  local pid; pid="$(host_pid)"; [ -z "$pid" ] && return 0
  kill "${1:--TERM}" "$pid" 2>/dev/null
  for _ in $(seq 1 90); do kill -0 "$pid" 2>/dev/null || break; sleep 1; done
  kill -0 "$pid" 2>/dev/null && { kill -9 "$pid" 2>/dev/null; sleep 1; }
  return 0
}

MODULE_ARGS=(); for m in setup-coding setup-team ryusei-intake ryusei-dispatch ryusei-card-links ryusei-pr-done vm-transport-process-guest; do MODULE_ARGS+=("--Cdax:Modules:$m:Enabled=true"); done
LANE_ARGS=(--Bazaar:Gateway:ClaudeLane:Enabled=true --Bazaar:Gateway:ClaudeLane:PooledModels:0=stub-model --Bazaar:Gateway:FreeLlmApi:Enabled=true
  "--Bazaar:Gateway:FreeLlmApi:BaseUrl=http://127.0.0.1:$MODEL_PORT/v1" --Bazaar:Gateway:FreeLlmApi:ApiKey=env:LOOP_FREELLM_KEY --Bazaar:Gateway:FreeLlmApi:DefaultModel=stub-model)
EXTRA_ARGS=()
start_host() { # owner id, then extra args
  local owner="$1"; shift
  stop_host
  local env_=(HOME=$PREFIX DOTNET_ROOT=$DOTNET_ROOT PATH=$DOTNET_ROOT:$PATH DOTNET_CLI_HOME=$PREFIX/dotnet-home DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
    Bazaar__Host__BootRoot=$PREFIX/boot Bazaar__Host__DataRoot=$PREFIX/data Bazaar__Database__Mode=Managed Bazaar__Database__BundleRoot=$PREFIX/pg
    Bazaar__Database__DataRoot=$PREFIX/data Bazaar__Database__Port=$DB_PORT Bazaar__Http__BlobRoot=$PREFIX/data/blobs Bazaar__Ops__DataDirectory=$PREFIX/data/ops
    Bazaar__Kodo__DataDirectory=$PREFIX/data/kodo DOTNET_ENVIRONMENT=Development Bazaar__Host__DataVolume__DevOptOut=true Bazaar__SealedVault__MountRootAttested=true Bazaar__SealedGit__TempRoot=$PREFIX/data/vault-mount/tmp LOOP_FREELLM_KEY=$KEY LOOP_DEV_TOKEN=$DEV_TOKEN)
  local args=(--Bazaar:Host:Status:Port=$STATUS_PORT --Bazaar:DevAuth:Enabled=true --Bazaar:DevAuth:TokenSecret=env:LOOP_DEV_TOKEN "--Bazaar:DevAuth:PrincipalId=$owner"
    --Bazaar:Gc:AgentPost:RequireSoulBinding=false --Cdax:Modules:talent-pool-http:Enabled=true "${MODULE_ARGS[@]}" "${LANE_ARGS[@]}" "$@")
  chown bazaar:bazaar "$HOST_LOG" 2>/dev/null
  echo "=== host start $(date -u +%FT%TZ)" >> "$HOST_LOG"
  (cd "$PREFIX/app" && nohup runuser -u bazaar -- env "${env_[@]}" dotnet Bazaar.Server.Host.dll "${args[@]}" >> "$HOST_LOG" 2>&1 &)
  for i in $(seq 1 240); do
    [ "$(curl -s -m 3 -o /dev/null -w '%{http_code}' "$STATUS/health/ready")" = 200 ] && { READY="$i"; return 0; }
    [ -n "$(host_pid)" ] || { READY=exited; return 1; }
    sleep 1
  done
  READY=timeout; return 1
}

pkill -9 -f Bazaar.LoopSoak.dll 2>/dev/null; pkill -9 -f Bazaar.InstallProof.dll 2>/dev/null
log "building the drivers"
dotnet build "$ROOT/tests/Bazaar.LoopSoak" -c Release -o "$OUT/loop" -v:q -nologo -clp:ErrorsOnly > "$OUT/build-loop.log" 2>&1 || { tail "$OUT/build-loop.log"; die "LoopSoak build failed"; }
dotnet build "$ROOT/tests/Bazaar.InstallProof" -c Release -o "$OUT/proof" -v:q -nologo -clp:ErrorsOnly > "$OUT/build-proof.log" 2>&1 || { tail "$OUT/build-proof.log"; die "InstallProof build failed"; }

if [ "$SKIP_INSTALL" = 0 ]; then
  log "installing a clean managed instance (team setup: intake, work loop, coding)"
  stop_host; pkill -u bazaar 2>/dev/null; sleep 3; rm -rf "$PREFIX"; rm -f "$OUT/owner-device.key"
  ARGS=(); for a in "${MODULE_ARGS[@]}" "${LANE_ARGS[@]}"; do ARGS+=(--host-arg "$a"); done
  SET='{"coding.enabled":true,"coding.repo":"sample","coding.git_noreply_email":"bazaar-app@users.noreply.invalid","coding.checks":"none","team.template":"core-engineering","team.intake":true,"team.work_loop":true}'
  bash "$ROOT/scripts/install/install-linux.sh" --development --keep-running --no-recovery-check --skip-prereqs --host-env LOOP_FREELLM_KEY=$KEY --log "$OUT/install.log" "${ARGS[@]}" --plan-settings "$SET" > "$OUT/install.out" 2>&1 \
    || { tail -30 "$OUT/install.out"; die "install failed"; }
fi
HBA=$PREFIX/data/pg/$PG_MAJOR/data/pg_hba.conf
grep -q 'loop trust' "$HBA" || { { echo "host all bazaar_admin 127.0.0.1/32 trust # loop trust"; cat "$HBA"; } > "$HBA.new"; chown bazaar "$HBA.new"; chmod 600 "$HBA.new"; mv "$HBA.new" "$HBA"; }
runuser -u bazaar -- /usr/lib/postgresql/$PG_MAJOR/bin/pg_ctl -D "$PREFIX/data/pg/$PG_MAJOR/data" reload > /dev/null
OWNER=$("${PSQL[@]}" -c "select id from human where role='owner' and status='active' limit 1"); [ -n "$OWNER" ] || die "no owner row"

log "host with the dev token and the talent pool routes; owner device signs the work-loop bundle; the roster is hired"
start_host "$OWNER" || die "host did not start: $READY"; r=$READY
dotnet "$OUT/proof/Bazaar.InstallProof.dll" grant --base "$STATUS" --token $DEV_TOKEN --db "$DB" --out "$OUT" > "$OUT/grant.out" 2>&1 || { tail "$OUT/grant.out"; die "grant failed"; }
declare -A AG; while IFS='|' read -r n i; do AG["$n"]="$i"; done < <("${PSQL[@]}" -c "select name, agent_id from agent")
for role in Architect "Backend Engineer" "Test Engineer" Reviewer; do [ -n "${AG[$role]:-}" ] || die "role $role was not hired"; done
log "role column of the roster: $("${PSQL[@]}" -F, -c "select string_agg(name || '=' || coalesce(role, 'NULL'), '; ') from agent where name <> 'Claude'")"

log "sample repo, guest agent, work share, stand-ins, compressed schedule"
R=$PREFIX/loop; mkdir -p "$R"/{main,work,vm-agents} /mnt/bazaar/workspace
if [ ! -d "$R/main/.git" ]; then
  (cd "$R/main" && git init -q -b main && mkdir -p src tests notes && printf '#!/bin/sh\necho ok\n' > src/ok.sh && printf '#!/bin/sh\n[ "$(sh src/ok.sh)" = ok ]\n' > tests/test.sh && touch notes/.keep \
    && git add . && git -c user.name=Seed -c user.email=seed@bazaar.invalid commit -q -m seed)
fi
dotnet publish "$ROOT/src/Bazaar.Guest.Agent" -c Release -o "$PREFIX/guest" -v:q -nologo > /dev/null 2>&1 || die "guest agent publish failed"
chown -R bazaar "$R" "$PREFIX/guest" /mnt/bazaar
dotnet "$OUT/loop/Bazaar.LoopSoak.dll" seed --db "$DB" --intake "$PREFIX/data/config/intake.json" --cycle-minutes $CYCLE --work-minutes $WORK --stagger-minutes $STAGGER | tee -a "$OUT/seed.out" > /dev/null

CODING=(--Coding:Harness:Enabled=true --Coding:Harness:Repo=sample "--Coding:Workspace:Root=$R/work" --Coding:Workspace:DefaultBranch=main
  --Coding:Workspace:Repos:0:Id=sample --Coding:Workspace:Repos:0:DefaultBranch=main "--Coding:Workspace:Repos:0:ClonePath=$R/main" --Coding:Workspace:Repos:0:Owner=acme --Coding:Workspace:Repos:0:Name=sample
  --Coding:Workspace:Repos:0:InstallationId=11 --Coding:Workspace:Repos:0:RepositoryId=99 --Coding:Harness:Git:AppNoreplyEmail=bazaar-app@users.noreply.invalid
  --Coding:Harness:Checks:Commands:0:Tool=sample-tests --Coding:Harness:Checks:Commands:0:Kind=Test --Coding:Harness:Checks:Commands:0:Argv:0=sh --Coding:Harness:Checks:Commands:0:Argv:1=tests/test.sh
  "--VmMounts:AgentsRoot=$R/vm-agents" --Vms:ProcessGuest:Enabled=true --Vms:ProcessGuest:AcknowledgeNoIsolation=true "--Vms:ProcessGuest:AgentCommand=$PREFIX/guest/Bazaar.Guest.Agent.dll")
i=0; for role in "Backend Engineer" "Test Engineer"; do
  id="${AG[$role]}"; vm="50a40000-0000-4000-8000-0000000004a$((i+1))"
  CODING+=("--Coding:Harness:Models:$id:ModelId=stub-model" "--Coding:Harness:Models:$id:Name=$role" "--Coding:Harness:Models:$id:Email=agent$i@bazaar.invalid" "--Coding:Harness:Models:$id:Whitelist:0=stub-model"
    "--Vms:ProcessGuest:Guests:$i:AgentId=$id" "--Vms:ProcessGuest:Guests:$i:VmId=$vm"); i=$((i+1))
done
# Loop timing, compressed. Shipped guards stay on (nothing here lifts them). Dispatch is limited to the two coding roles; revive and the planning round run on short clocks.
PID_PROJECT=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["Bazaar"]["Intake"]["ProjectId"])' "$PREFIX/data/config/intake.json")
EXTRA_ARGS=(--Bazaar:Dispatch:EligibleRoles:0="Backend Engineer" --Bazaar:Dispatch:EligibleRoles:1="Test Engineer" --Bazaar:Dispatch:EligibleRoles:2="Test Engineer"
  --Bazaar:Planning:Every=$PLAN_EVERY --Bazaar:Revive:IdleGap=00:06:00 --Bazaar:Revive:ReassignAfter=00:40:00 --Bazaar:Revive:MinResumesBeforeReassign=2 --Bazaar:Revive:MaxResumesPerAgentPerHour=6)
log "host with the coding harness, the process guest and the loop timings"
start_host "$OWNER" "${CODING[@]}" "${EXTRA_ARGS[@]}" || { tail -30 "$HOST_LOG"; die "host did not start: $READY"; }; r=$READY
log "host ready after ${r}s"

log "starting the driver: $MINUTES minutes"
SOAK_START=$(date +%s)
dotnet "$OUT/loop/Bazaar.LoopSoak.dll" run --ws "ws://127.0.0.1:$STATUS_PORT/ws" --token $DEV_TOKEN --db "$DB" --intake "$PREFIX/data/config/intake.json" --minutes "$MINUTES" --out "$OUT" \
  --model-port $MODEL_PORT --cycle-minutes $CYCLE --work-minutes $WORK --stagger-minutes $STAGGER --accept-after-minutes $ACCEPT --stall-probability $STALL_P --zombie-probability $ZOMBIE_P > "$OUT/driver.log" 2>&1 &
DRIVER_PID=$!

sample_loop() {
  echo "time,host_pid,rss_kb,threads,fds,pg_backends,host_log_lines" > "$OUT/process-metrics.csv"
  while kill -0 "$DRIVER_PID" 2>/dev/null; do
    local pid rss thr fds; pid="$(host_pid)"
    if [ -n "$pid" ] && [ -d "/proc/$pid" ]; then rss="$(awk '/VmRSS/{print $2}' /proc/$pid/status)"; thr="$(awk '/Threads/{print $2}' /proc/$pid/status)"; fds="$(ls /proc/$pid/fd 2>/dev/null | wc -l)"; else rss=; thr=; fds=; fi
    echo "$(date -u +%FT%TZ),${pid:-},${rss:-},${thr:-},${fds:-},$(ps -eo args | grep -c '^postgres: '),$(wc -l < "$HOST_LOG")" >> "$OUT/process-metrics.csv"
    sleep 30
  done
}
sample_loop & SAMPLER_PID=$!

fault_restart() { log "FAULT host restart (SIGTERM)"; local t0; t0=$(date +%s); stop_host -TERM; start_host "$OWNER" "${CODING[@]}" "${EXTRA_ARGS[@]}"; r=$READY; log "host restarted: ready after ${r}s (down $(( $(date +%s) - t0 ))s)"; }
fault_hostkill() { log "FAULT kill the host (SIGKILL)"; local t0; t0=$(date +%s); stop_host -KILL; start_host "$OWNER" "${CODING[@]}" "${EXTRA_ARGS[@]}"; r=$READY; log "host started after a kill: ready after ${r}s (down $(( $(date +%s) - t0 ))s)"; }
fault_pgkill() {
  local pidfile="$PREFIX/data/pg/$PG_MAJOR/data/postmaster.pid" old new; old="$(head -1 "$pidfile" 2>/dev/null)"
  log "FAULT kill the postmaster (SIGKILL), pid $old"; kill -9 "$old" 2>/dev/null
  for i in $(seq 1 180); do sleep 1; new="$(head -1 "$pidfile" 2>/dev/null)"
    [ -n "$new" ] && [ "$new" != "$old" ] && kill -0 "$new" 2>/dev/null && [ "$(curl -s -m 5 -o /dev/null -w '%{http_code}' "$STATUS/health/ready")" = 200 ] && { log "postgres back (pid $new), host ready after ~${i}s"; return 0; }
  done; log "!!! the host did not bring postgres back within 180 s"
}
if [ "$FAULTS" = 1 ]; then
  ( n=0; sleep $((25*60)); while kill -0 "$DRIVER_PID" 2>/dev/null; do
      case $((n % 3)) in 0) fault_restart ;; 1) fault_pgkill ;; 2) fault_hostkill ;; esac; n=$((n+1))
      for _ in $(seq 1 $((FAULT_EVERY*30))); do kill -0 "$DRIVER_PID" 2>/dev/null || break; sleep 2; done
    done ) & FAULTS_PID=$!
fi

wait "$DRIVER_PID"; DRIVER_RC=$?
kill "$SAMPLER_PID" ${FAULTS_PID:-} 2>/dev/null; wait 2>/dev/null
log "driver exited with $DRIVER_RC after $(( $(date +%s) - SOAK_START ))s"
{
  echo "# Work-loop soak report"; echo
  echo "Run: $(date -u +%FT%TZ), $MINUTES minutes, cycle $CYCLE min with $WORK min of work, commit $(git -C "$ROOT" rev-parse --short HEAD), faults $FAULTS (every $FAULT_EVERY min after 25)"
  echo; echo "## Events"; echo '```'; cat "$EVENTS"; echo '```'
  echo; echo "## Driver summary"; echo '```'; cat "$OUT/summary.txt" 2>/dev/null || echo "(no summary)"; echo '```'
  echo; echo "## Host process (first, middle, last sample)"; echo '```'
  awk -F, 'NR==1{print;next} {n++; l[n]=$0} END{if(n){print l[1]; print l[int((n+1)/2)]; print l[n]}}' "$OUT/process-metrics.csv"
  echo "peak rss_kb $(awk -F, 'NR>1 && $3+0>m{m=$3+0} END{print m}' "$OUT/process-metrics.csv"), peak threads $(awk -F, 'NR>1 && $4+0>m{m=$4+0} END{print m}' "$OUT/process-metrics.csv"), peak backends $(awk -F, 'NR>1 && $6+0>m{m=$6+0} END{print m}' "$OUT/process-metrics.csv")"; echo '```'
  echo; echo "## What the host logged (warn and above, grouped)"; echo '```'
  grep -E '^(warn|fail|crit)' "$HOST_LOG" | sed -E 's/[0-9a-f]{8}-[0-9a-f-]{27}/<id>/g; s/[0-9]+/N/g' | sort | uniq -c | sort -rn | head -40; echo '```'
} > "$OUT/REPORT.md"
cp "$HOST_LOG" "$OUT/host.log" 2>/dev/null
log "report: $OUT/REPORT.md"; exit 0
