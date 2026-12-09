#!/bin/sh
# Builds ONE sealed Linux golden VM image for the KVM backend with the Bazaar guest agent baked in, then verifies it
# (docs/design/16 "Golden image build"). The base image is never modified; an existing image is never overwritten.
#
#   usage: build-linux-golden-image.sh --base <cloud-image> --base-sha256 <hex> --out <dir> [options]
#
#   --base <path>            the operator's Linux base disk (an Ubuntu cloud image works; it must already carry qemu-guest-agent)
#   --base-sha256 <hex>      the SHA-256 you pin for it; a different file stops the build
#   --out <dir>              the KVM ImageDirectory: receives <image-id>.qcow2 (read-only) and <image-id>.seal.json
#   --image-version <n>      recipe version N (default 1)
#   --image-id <guid>        the image id that names the file (default: a new one)
#   --package <name>         extra package to install (repeatable; needs the network inside the build appliance)
#   --root <path>            agent root (repeatable; default /mnt/bazaar/workspace first, /mnt/bazaar/soul, /var/lib/bazaar, /run/bazaar/display)
#   --rid <linux-x64|linux-arm64>   guest architecture (default linux-x64; the base image must match)
#
# Needs: dotnet (SDK in global.json), qemu-img (qemu-utils), virt-customize and virt-cat (libguestfs-tools). No KVM is needed:
# the image is edited offline, not booted. Tool names and limits: Bazaar__VmImageBuild__* environment variables
# (QemuImgPath, VirtCustomizePath, VirtCatPath, ToolTimeoutSeconds, AllowNetwork, NonceWaitSeconds, VsockPort).
# Exit: 0 built and verified, 1 build or verification failed, 2 bad usage or a missing program.
set -eu

root=$(cd "$(dirname "$0")/../.." && pwd)
rid=${BAZAAR_IMAGE_RID:-linux-x64}
abs() { case "$1" in /*) printf '%s' "$1" ;; *) printf '%s/%s' "$(pwd)" "$1" ;; esac; }

# Processed options are appended to the end of "$@" (so paths with spaces survive); a sentinel marks where the input ends.
set -- "$@" --end-of-input
while [ "$1" != "--end-of-input" ]; do
  case "$1" in
    --rid) [ "$2" != "--end-of-input" ] || { echo "--rid needs a value" >&2; exit 2; }; rid=$2; shift 2 ;;
    --base|--out) [ "$2" != "--end-of-input" ] || { echo "$1 needs a value" >&2; exit 2; }; name=$1; value=$(abs "$2"); shift 2; set -- "$@" "$name" "$value" ;;
    --base-sha256|--image-version|--image-id|--package|--root) [ "$2" != "--end-of-input" ] || { echo "$1 needs a value" >&2; exit 2; }; name=$1; value=$2; shift 2; set -- "$@" "$name" "$value" ;;
    -h|--help) sed -n '2,19p' "$0"; exit 0 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
done
shift

case "$rid" in
  linux-x64|linux-arm64) ;;
  *) echo "unsupported runtime identifier: $rid" >&2; exit 2 ;;
esac
for program in dotnet "${Bazaar__VmImageBuild__QemuImgPath:-qemu-img}" "${Bazaar__VmImageBuild__VirtCustomizePath:-virt-customize}" "${Bazaar__VmImageBuild__VirtCatPath:-virt-cat}"; do
  command -v "$program" >/dev/null 2>&1 || { echo "missing program: $program (install dotnet, qemu-utils and libguestfs-tools)" >&2; exit 2; }
done

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

echo "publishing the guest agent ($rid, native AOT)"
dotnet publish "$root/src/Bazaar.Guest.Agent/Bazaar.Guest.Agent.csproj" -c Release -r "$rid" -p:PublishAot=true -p:SelfContained=true -o "$work/agent" --nologo -v q
agent_version=$(dotnet msbuild "$root/src/Bazaar.Guest.Agent/Bazaar.Guest.Agent.csproj" -getProperty:Version -nologo | tr -d '[:space:]')
# The agent reports the first three parts of its assembly version in Hello (GuestAgentOptions.AgentVersion).
agent_version=$(printf '%s' "$agent_version" | cut -d. -f1-3 | cut -d+ -f1 | cut -d- -f1)

echo "building the image tool"
dotnet publish "$root/tools/Bazaar.VmImageBuild.Cli/Bazaar.VmImageBuild.Cli.csproj" -c Release -o "$work/cli" --nologo -v q

echo "building and sealing the image (agent $agent_version)"
dotnet "$work/cli/Bazaar.VmImageBuild.Cli.dll" build --agent "$work/agent/Bazaar.Guest.Agent" --agent-version "$agent_version" "$@"
