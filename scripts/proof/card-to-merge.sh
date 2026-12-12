#!/usr/bin/env bash
# Fresh-install proof: a card in Ready, claimed and coded by a hired engineer in the process guest, on a clean managed Linux install.
# Docs section this implements: docs/design/34 "Fresh-install proof" (PROPOSED), docs/runbooks/card-to-merge.md.
#
#   sudo scripts/proof/card-to-merge.sh [--out DIR] [--timeout-seconds N] [--skip-install]
#
# Steps: install (Setup.Coding + Setup.Team on, Claude lane on a scripted model) -> restart with the proof's dev token and talent-pool-http ->
# driver `grant` (owner device signs the work-loop bundle once, hires the roster) -> sample repo, guest agent, work-share mount point ->
# driver `seed` (named stand-ins, see tests/Bazaar.InstallProof/Seed.cs) -> restart with the coding host config and the process guest ->
# driver `run` (card Ready -> dispatch -> claim -> read, patch, run_checks, git_commit, schedule -> Review).
# Wipes /opt/bazaar. Not for a machine that holds a real install.
set -euo pipefail

REPO="$(cd "$(dirname "$0")/../.." && pwd)"
PREFIX=/opt/bazaar
OUT=/tmp/bazaar-card-to-merge
TIMEOUT=300
SKIP_INSTALL=0
MODEL_PORT=7391
STATUS_PORT=7390
DB_PORT=54320
DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH"

while [ $# -gt 0 ]; do
  case "$1" in
    --out) OUT="$2"; shift 2 ;;
    --timeout-seconds) TIMEOUT="$2"; shift 2 ;;
    --skip-install) SKIP_INSTALL=1; shift ;;
    *) echo "unknown option $1" >&2; exit 64 ;;
  esac
done
[ "$(id -u)" = 0 ] || { echo "run as root (sudo)" >&2; exit 77; }
mkdir -p "$OUT"
DB="Host=127.0.0.1;Port=$DB_PORT;Username=bazaar_admin;Database=postgres"
PSQL=(psql -h 127.0.0.1 -p "$DB_PORT" -U bazaar_admin postgres -At)
DRIVER="$OUT/driver"
KEY=proof-key-123
DEV_TOKEN=proof-dev-token
step() { echo; echo "== $*"; }

stop_host() {
  pkill -u bazaar -f Bazaar.Server.Host.dll 2>/dev/null || true
  for _ in $(seq 1 30); do pgrep -u bazaar -f Bazaar.Server.Host.dll >/dev/null || return 0; sleep 1; done
}

start_host() { # extra host args follow
  local owner="$1"; shift
  stop_host
  local env_=(HOME=$PREFIX DOTNET_ROOT=$DOTNET_ROOT PATH=$DOTNET_ROOT:$PATH DOTNET_CLI_HOME=$PREFIX/dotnet-home DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
    Bazaar__Host__BootRoot=$PREFIX/boot Bazaar__Host__DataRoot=$PREFIX/data Bazaar__Database__Mode=Managed Bazaar__Database__BundleRoot=$PREFIX/pg
    Bazaar__Database__DataRoot=$PREFIX/data Bazaar__Database__Port=$DB_PORT Bazaar__Http__BlobRoot=$PREFIX/data/blobs Bazaar__Ops__DataDirectory=$PREFIX/data/ops
    Bazaar__Kodo__DataDirectory=$PREFIX/data/kodo DOTNET_ENVIRONMENT=Development Bazaar__Host__DataVolume__DevOptOut=true PROOF_FREELLM_KEY=$KEY PROOF_DEV_TOKEN=$DEV_TOKEN)
  local args=(--Bazaar:Host:Status:Port=$STATUS_PORT --Bazaar:DevAuth:Enabled=true --Bazaar:DevAuth:TokenSecret=env:PROOF_DEV_TOKEN "--Bazaar:DevAuth:PrincipalId=$owner"
    --Bazaar:Gc:AgentPost:RequireSoulBinding=false --Cdax:Modules:talent-pool-http:Enabled=true "${MODULE_ARGS[@]}" "${LANE_ARGS[@]}" "$@")
  [ -f "$PREFIX/host.log" ] && cat "$PREFIX/host.log" >> "$PREFIX/host.history.log" && : > "$PREFIX/host.log"
  (cd "$PREFIX/app" && nohup runuser -u bazaar -- env "${env_[@]}" dotnet Bazaar.Server.Host.dll "${args[@]}" >> "$PREFIX/host.log" 2>&1 &)
  for i in $(seq 1 120); do
    [ "$(curl -s -m 3 -o /dev/null -w '%{http_code}' "http://127.0.0.1:$STATUS_PORT/health/ready")" = 200 ] && { echo "host ready after ${i}s"; return 0; }
    sleep 1
  done
  echo "host did not become ready" >&2; tail -40 "$PREFIX/host.log" >&2; return 1
}

MODULE_ARGS=()
for m in setup-coding setup-team ryusei-intake ryusei-dispatch ryusei-card-links ryusei-pr-done vm-transport-process-guest; do MODULE_ARGS+=("--Cdax:Modules:$m:Enabled=true"); done
LANE_ARGS=(--Bazaar:Gateway:ClaudeLane:Enabled=true --Bazaar:Gateway:ClaudeLane:PooledModels:0=stub-model --Bazaar:Gateway:FreeLlmApi:Enabled=true
  "--Bazaar:Gateway:FreeLlmApi:BaseUrl=http://127.0.0.1:$MODEL_PORT/v1" --Bazaar:Gateway:FreeLlmApi:ApiKey=env:PROOF_FREELLM_KEY --Bazaar:Gateway:FreeLlmApi:DefaultModel=stub-model)

step "driver build"
(cd "$REPO" && DOTNET_CLI_USE_MSBUILD_SERVER=0 dotnet build tests/Bazaar.InstallProof -c Release -o "$DRIVER" 2>&1 | tail -3)

if [ "$SKIP_INSTALL" = 0 ]; then
  step "install"
  stop_host
  pkill -u bazaar 2>/dev/null || true
  sleep 3
  rm -rf "$PREFIX"
  rm -f "$OUT/owner-device.key" "$OUT/roster.json"   # a device key belongs to one install's owner
  ARGS=()
  for a in "${MODULE_ARGS[@]}" "${LANE_ARGS[@]}"; do ARGS+=(--host-arg "$a"); done
  SET='{"coding.enabled":true,"coding.repo":"sample","coding.git_noreply_email":"bazaar-app@users.noreply.invalid","coding.checks":"none","team.template":"core-engineering","team.intake":true,"team.work_loop":true}'
  (cd "$REPO" && DOTNET_CLI_USE_MSBUILD_SERVER=0 bash scripts/install/install-linux.sh --development --keep-running --no-recovery-check --skip-prereqs \
    --host-env PROOF_FREELLM_KEY=$KEY --log "$OUT/install.log" "${ARGS[@]}" --plan-settings "$SET") > "$OUT/install.out" 2>&1 \
    || { tail -40 "$OUT/install.out"; exit 1; }
  tail -5 "$OUT/install.out"
fi

step "database access for the driver (local trust line for bazaar_admin on loopback)"
HBA=$PREFIX/data/pg/18/data/pg_hba.conf
if ! grep -q 'proof trust' "$HBA"; then
  { echo "host all bazaar_admin 127.0.0.1/32 trust # proof trust"; cat "$HBA"; } > "$HBA.new"
  chown bazaar "$HBA.new"; chmod 600 "$HBA.new"; mv "$HBA.new" "$HBA"
fi
runuser -u bazaar -- /usr/lib/postgresql/18/bin/pg_ctl -D "$PREFIX/data/pg/18/data" reload >/dev/null
OWNER=$("${PSQL[@]}" -c "select id from human where role='owner' and status='active' limit 1")
echo "owner $OWNER"

step "host with the proof dev token and the talent pool routes"
start_host "$OWNER"

step "owner device signs the work-loop bundle; the roster is hired"
dotnet "$DRIVER/Bazaar.InstallProof.dll" grant --base "http://127.0.0.1:$STATUS_PORT" --token $DEV_TOKEN --db "$DB" --out "$OUT" --model-port "$MODEL_PORT"
ENG=$("${PSQL[@]}" -c "select agent_id from agent where name='Backend Engineer' limit 1")
echo "engineer $ENG"

step "sample repo, guest agent, work share mount point"
R=$PREFIX/proof
mkdir -p "$R"/{main,work,vm-agents} /mnt/bazaar/workspace
if [ ! -d "$R/main/.git" ]; then
  (cd "$R/main" && git init -q -b main && mkdir -p src tests \
    && printf '#!/bin/sh\n# add two integers\necho $(($1 - $2))\n' > src/add.sh \
    && printf '#!/bin/sh\n[ "$(sh src/add.sh 2 3)" = 5 ] || { echo "add 2 3 should be 5"; exit 1; }\n' > tests/test.sh \
    && git add . && git -c user.name=Seed -c user.email=seed@bazaar.invalid commit -q -m "seed: add.sh subtracts")
fi
(cd "$REPO" && DOTNET_CLI_USE_MSBUILD_SERVER=0 dotnet publish src/Bazaar.Guest.Agent -c Release -o "$PREFIX/guest" 2>&1 | tail -1)
chown -R bazaar "$R" "$PREFIX/guest" /mnt/bazaar

step "stand-ins (see GAPS.md)"
dotnet "$DRIVER/Bazaar.InstallProof.dll" seed --db "$DB" --engineer "$ENG"

step "host with the coding harness and the process guest"
start_host "$OWNER" \
  --Coding:Harness:Enabled=true --Coding:Harness:Repo=sample "--Coding:Workspace:Root=$R/work" --Coding:Workspace:DefaultBranch=main \
  --Coding:Workspace:Repos:0:Id=sample --Coding:Workspace:Repos:0:DefaultBranch=main "--Coding:Workspace:Repos:0:ClonePath=$R/main" \
  --Coding:Workspace:Repos:0:Owner=acme --Coding:Workspace:Repos:0:Name=sample --Coding:Workspace:Repos:0:InstallationId=11 --Coding:Workspace:Repos:0:RepositoryId=99 \
  "--Coding:Harness:Models:$ENG:ModelId=stub-model" "--Coding:Harness:Models:$ENG:Name=Backend Engineer" "--Coding:Harness:Models:$ENG:Email=engineer@bazaar.invalid" "--Coding:Harness:Models:$ENG:Whitelist:0=stub-model" \
  --Coding:Harness:Git:AppNoreplyEmail=bazaar-app@users.noreply.invalid \
  --Coding:Harness:Checks:Commands:0:Tool=sample-build --Coding:Harness:Checks:Commands:0:Kind=Build --Coding:Harness:Checks:Commands:0:Argv:0=sh --Coding:Harness:Checks:Commands:0:Argv:1=-n --Coding:Harness:Checks:Commands:0:Argv:2=src/add.sh \
  --Coding:Harness:Checks:Commands:1:Tool=sample-tests --Coding:Harness:Checks:Commands:1:Kind=Test --Coding:Harness:Checks:Commands:1:Argv:0=sh --Coding:Harness:Checks:Commands:1:Argv:1=tests/test.sh \
  "--VmMounts:AgentsRoot=$R/vm-agents" --Vms:ProcessGuest:Enabled=true --Vms:ProcessGuest:AcknowledgeNoIsolation=true "--Vms:ProcessGuest:AgentCommand=$PREFIX/guest/Bazaar.Guest.Agent.dll" \
  "--Vms:ProcessGuest:Guests:0:AgentId=$ENG" --Vms:ProcessGuest:Guests:0:VmId=50a40000-0000-4000-8000-0000000004a1

step "card Ready to Review"
pkill -f Bazaar.InstallProof.dll 2>/dev/null || true
dotnet "$DRIVER/Bazaar.InstallProof.dll" run --ws "ws://127.0.0.1:$STATUS_PORT/ws" --token $DEV_TOKEN --db "$DB" --engineer "$ENG" \
  --repo "$R/main" --intake "$PREFIX/data/config/intake.json" --model-port "$MODEL_PORT" --timeout-seconds "$TIMEOUT" | tee "$OUT/run.out"

# The engineer's scripted turn called `review`; the host logs what its context sources read (counts only). The hired Reviewer agent then ran the review
# (doc 17 "Reviewer session and result sink"), posted it to the card's chat and set the card's approval flag.
step "review context read by the host"
grep -h "Review context for" "$PREFIX/host.log" | sed 's/^ *//' | tee "$OUT/review.out"
if grep -Eq "[1-9][0-9]* of [0-9]+ changed files read" "$OUT/review.out" && grep -q "card found True" "$OUT/review.out" \
   && grep -Eq "[1-9][0-9]* chat lines read" "$OUT/review.out" && grep -Eq "[1-9][0-9]* check runs found" "$OUT/review.out"; then
  echo "review context: diff, card, chat and checks all read"
else
  echo "review context incomplete" >&2
  exit 1
fi

step "review result on the card and in the chat"
if grep -q "review approved_by_reviewer=true" "$OUT/run.out" && grep -Eq "review posts by reviewer=[1-9]" "$OUT/run.out" && grep -q "review:succeeded" "$OUT/run.out"; then
  echo "review: succeeded, approval flag set by the reviewer, result posted in the card's chat"
else
  echo "review result missing (see run.out)" >&2
  exit 1
fi
