# Spike S-HYPERV-REALHOST: the Hyper-V backend on a real host

Run on the owner's PC (Windows 11 Pro, build 26300, Hyper-V enabled), 2026-12-10. Design source: `docs/design/16-agent-vms-and-environments.md` ("Integration (real Hyper-V, NUC only, `Category=Hyperv`)"). Test project: `tests/Bazaar.Server.Vms.HyperV.RealHostTests`.

## What runs and how

The project is skipped unless `BAZAAR_HYPERV_REALHOST=1`. It needs an elevated process or a Hyper-V Administrators member. Scratch files go under `V:\git` only (default `V:\git\Bazaar.Workspace\hyperv-realhost-scratch`; override with `BAZAAR_HYPERV_SCRATCH`, still under `V:\git`). Every VM a test creates is removed afterwards. No network switch is created and no VM gets a network connection.

From an unelevated shell on the owner's PC:

```powershell
sudo powershell -NoProfile -Command "$env:BAZAAR_HYPERV_REALHOST='1'; Set-Location <worktree>; dotnet test --project tests/Bazaar.Server.Vms.HyperV.RealHostTests"
```

## Tier 1: lifecycle on a blank parent disk (runs now)

A blank 64 MB dynamic VHDX named `<32 hex>.vhdx` stands in for a golden image. It has no OS, so the VM starts and then fails to boot; that is enough to prove the host script and the state machine.

| Check | Result |
|---|---|
| Differencing child disk, generation 2 VM, static memory | pass |
| Hardening read back from the host: no automatic checkpoints, no DVD drive, no connected network adapter, no nested virtualization | pass |
| Start, force stop, state reporting | pass |
| Checkpoint and restore (backend allows them only while the VM is off or saved) | pass |
| Save state, then start again from the saved state | pass |
| Retire removes the VM and its disk folder | **found a bug, fixed** (below) |
| Remove of a missing VM succeeds; parent disk delete by its own name only, twice | pass |

**Bug found and fixed.** After a checkpoint was restored, `Remove` left `disk.vhdx` behind: the VM's current disk was a `.avhdx`, which the script's ownership check (`.vhdx` only) skips, and the base disk was never removed. `HyperVScript` now also deletes the VM's own `disk.vhdx` under the same ownership rule, whether or not the VM still exists.

## Tier 2: boot and GuestChannel ping (needs a golden image)

`HyperVGoldenImageTests` creates a VM from `BAZAAR_HYPERV_GOLDEN_IMAGE` (a VHDX with the guest agent baked in; `BAZAAR_HYPERV_GOLDEN_OS` is `Windows` or `Linux`, default Linux), starts it, delivers the nonce with `Copy-VMFile`, listens on the Hyper-V socket, checks the Hello and runs one command over the channel. **Not run: no golden image exists on this PC yet** (the Linux image is being built separately). The image's boot unit must start the agent with `--nonce-file`, `--nonce-wait-seconds` and `--vm-id` set to the hypervisor VM id, and the default service GUID must be registered once under `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization\GuestCommunicationServices` (admin, no reboot).

## Still open

- Tier 2 on a real image; `Copy-VMFile` and the hypervisor VM id as the Hello id have not been seen live.
- Boot-time and density measurements stay with spikes S8 and S9.
