#!/usr/bin/env bash
# Local gate for PostgreSQL 19 (CI is off on purpose, so this stands in for the `build-test-pg19` leg of .github/workflows/ci.yml; ROADMAP-TECHNICAL T2 and T10).
# It starts a throwaway PostgreSQL 19 cluster with pgvector, the same server settings as the CI leg, points BAZAAR_TEST_PG at it, and runs the build and tests
# against it. Optionally it also runs the 18 to 19 upgrade drill. Exit 0 = everything asked for passed.
#
#   scripts/ci/pg19-gate.sh [--cmd "COMMAND"] [--with-upgrade-drill] [--port N] [--keep]
#
# Default command is ./build.sh (restore, build, all tests, format check), as in the CI leg. --cmd narrows it, for example
# --cmd 'dotnet test --project tests/Bazaar.Server.Host.Tests -c Release'. --with-upgrade-drill then runs `sudo scripts/drill/pg-upgrade-drill.sh` (needs root).
# Needs the PostgreSQL 19 server and pgvector packages (apt.postgresql.org: postgresql-19, postgresql-19-pgvector). Not for Windows: the 19 bundle is not published.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PORT=54319; CMD="./build.sh"; DRILL=0; KEEP=0
while [ $# -gt 0 ]; do
  case "$1" in
    --cmd) CMD="$2"; shift 2 ;;
    --with-upgrade-drill) DRILL=1; shift ;;
    --port) PORT="$2"; shift 2 ;;
    --keep) KEEP=1; shift ;;
    *) echo "unknown option: $1" >&2; exit 64 ;;
  esac
done

PGBIN="${BAZAAR_PG19_BIN:-/usr/lib/postgresql/19/bin}"
[ -x "$PGBIN/postgres" ] || { echo "PostgreSQL 19 binaries not found in $PGBIN (apt install postgresql-19 postgresql-19-pgvector, or set BAZAAR_PG19_BIN)." >&2; exit 2; }
[ -f "$("$PGBIN/pg_config" --sharedir)/extension/vector.control" ] || { echo "pgvector is not installed for PostgreSQL 19 (postgresql-19-pgvector)." >&2; exit 2; }

# PostgreSQL refuses to run as root: run it as the invoking user, or as `postgres` when root.
RUN=(); [ "$(id -u)" -eq 0 ] && RUN=(runuser -u postgres --)
WORK="$(mktemp -d /tmp/bazaar-pg19-gate.XXXXXX)"; chmod 755 "$WORK"
[ "$(id -u)" -eq 0 ] && chown postgres "$WORK"
DATA="$WORK/data"
cleanup() { "${RUN[@]}" "$PGBIN/pg_ctl" -D "$DATA" -m immediate stop >/dev/null 2>&1; [ "$KEEP" -eq 1 ] || rm -rf "$WORK"; }
trap cleanup EXIT

echo "== PostgreSQL 19 gate: cluster on 127.0.0.1:$PORT in $WORK"
PWFILE="$WORK/pw"; echo bazaar > "$PWFILE"; [ "$(id -u)" -eq 0 ] && chown postgres "$PWFILE"
"${RUN[@]}" "$PGBIN/initdb" -D "$DATA" -U postgres --pwfile="$PWFILE" --auth=scram-sha-256 -E UTF8 >"$WORK/initdb.log" 2>&1 || { cat "$WORK/initdb.log" >&2; exit 2; }
# The settings of the CI leg: tests open many connections and create many tables, and need no durability.
"${RUN[@]}" "$PGBIN/pg_ctl" -D "$DATA" -w -l "$WORK/pg.log" \
  -o "-p $PORT -h 127.0.0.1 -c unix_socket_directories=$WORK -c max_locks_per_transaction=512 -c max_connections=500 -c fsync=off -c synchronous_commit=off -c full_page_writes=off" start >/dev/null \
  || { tail -n 30 "$WORK/pg.log" >&2; exit 2; }
export BAZAAR_TEST_PG="Host=127.0.0.1;Port=$PORT;Username=postgres;Password=bazaar"
VERSION="$(PGPASSWORD=bazaar "$PGBIN/psql" -h 127.0.0.1 -p "$PORT" -U postgres -Atqc 'show server_version')"
case "$VERSION" in 19.*) ;; *) echo "error: the gate cluster reports PostgreSQL $VERSION, not 19" >&2; exit 2 ;; esac
PGPASSWORD=bazaar "$PGBIN/psql" -h 127.0.0.1 -p "$PORT" -U postgres -Atqc 'create extension vector; select extversion from pg_extension where extname = $$vector$$' | sed 's/^/pgvector /'
echo "server_version $VERSION"

rc=0
echo "== running: $CMD"
( cd "$ROOT" && bash -c "$CMD" ) || rc=$?
if [ "$rc" -eq 0 ] && [ "$DRILL" -eq 1 ]; then
  echo "== 18 to 19 upgrade drill"
  "$ROOT/scripts/drill/pg-upgrade-drill.sh" || rc=$?
fi
[ "$rc" -eq 0 ] && echo "== PostgreSQL 19 gate passed" || echo "== PostgreSQL 19 gate FAILED (exit $rc)" >&2
exit "$rc"
