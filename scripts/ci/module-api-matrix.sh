#!/usr/bin/env bash
# Local module API gate (CI is off). Runs each module's contract test project and writes a compatibility matrix.
# Usage: scripts/ci/module-api-matrix.sh <out.md> <test-project.csproj>...
# Each row: module, module version (from the module's manifest, passed as MODULE_VERSION env), server build (git short sha),
# dependencies (DEPS env, "id=ver;..."), passed (yes/no). The table is sorted by module, module version, then server build.
set -euo pipefail

out="$1"; shift
server_build="$(git rev-parse --short=7 HEAD 2>/dev/null || echo unknown)"
rows="$(mktemp)"
trap 'rm -f "$rows"' EXIT

for proj in "$@"; do
  name="$(basename "$proj" .csproj)"
  module="${name%.Tests}"
  module="${module%.Contracts}"
  version="${MODULE_VERSION:-unknown}"
  deps="${DEPS:-none}"
  if dotnet test "$proj" -c Release --nologo >/dev/null 2>&1; then passed=yes; else passed=no; fi
  printf '%s\t%s\t%s\t%s\t%s\n' "$module" "$version" "$server_build" "$deps" "$passed" >> "$rows"
done

{
  echo "| Module | Module version | Server build | Dependencies | Passed |"
  echo "| --- | --- | --- | --- | --- |"
  sort -t "$(printf '\t')" -k1,1 -k2,2 -k3,3 "$rows" | awk -F'\t' '{ printf "| %s | %s | %s | %s | %s |\n", $1, $2, $3, $4, $5 }'
} > "$out"
echo "wrote $out"
