# Optional VM providers: microVM, Android, iOS and macOS

Status: PROPOSED (owner request, 2026-11-19). Nothing here is DECIDED until the owner answers the questions in section 12. Owner answer (card, 2026-11-19): Android only for now. The iOS, macOS and Mac node parts (sections 3, 5.2, 5.3, 6 and work packages 5 to 8) are PARKED until the owner has a Mac: no real Mac node link, `simctl` adapter or macOS helper is built. Work packages 5 to 7 are built against fakes only (section 14), as optional modules that are off by default. microVM and Android are built first. Platform facts carry a tag: SOURCED (vendor documentation), MEASURED (this repo's notes) or UNVERIFIED (needs the spike in section 11). Apple licensing statements are a reading of public terms, not legal advice; counsel reviews them before any public release.
Depends on: `16-agent-vms-and-environments.md` (VM contract, lifecycle, settings), `50-windows-sandbox-provider.md` (provider capability report, host-compatibility metadata), `03-server-host-and-providers.md` (provider selection), `59-desktop-density-and-guest-display.md` (display sources, admission governor), `15-security-taint-and-approvals.md`, `42-deps-as-modules.md` (toolchains as Deps), `45-onboarding.md` (setup wizard) · Used by: `17-coding-agent-harness.md`, `26-fun-systems.md` (Playtest), `20-engine-integration-api.md`

## 1. Purpose and short answers
The owner asked three things on 2026-11-19: are VMs modules, do the providers (Hyper-V, Windows Sandbox, microVM and so on) still exist, and can Android, iOS and macOS guests be separate, optional modules that the server owner or installer picks, and that cost nothing until used. They matter for development: an agent that builds a mobile app needs somewhere to run it.

**Are VMs modules? Yes, one module per provider.** `Bazaar.Server.Vms` holds the shared contract and lifecycle (`IVmBackend`, state machine, golden images, environments). Each provider is its own project behind that contract:

| Provider | Project | Host | Status |
|---|---|---|---|
| Hyper-V | Hyper-V backend module | Windows | PR #688, not merged |
| KVM/QEMU | `Bazaar.Server.Vms.Kvm` | Linux | PR #840, not merged |
| Windows Sandbox | `Bazaar.Server.Vms.WindowsSandbox` (doc 50) | Windows | dropped for agent VMs (owner, 2026-12-10); merged; not registered in any host composition |
| microVM (Firecracker, Cloud Hypervisor) | `Bazaar.Server.Vms.MicroVm` (this doc) | Linux with KVM | PROPOSED |
| Android emulator | `Bazaar.Server.Vms.Android` (this doc) | Windows, Linux, macOS | PROPOSED |
| iOS Simulator | `Bazaar.Server.Vms.Ios` (this doc) | macOS only | PROPOSED |
| macOS VM | `Bazaar.Server.Vms.MacOs` (this doc) | Apple silicon Mac only | PROPOSED |

**Other VM modules around them** (not providers): `Bazaar.Server.VmDisplay` (screenshots and input, doc 59), `Bazaar.Server.VmDensity` (admission governor, doc 59), mounts, egress and guest transport (doc 16 WP7 to WP9).

## 2. Scope
- Four new optional provider modules (microVM, Android, iOS, macOS), one shared abstractions project for the device three, and one client module. None is on by default.
- Doc 16's topology is unchanged: every agent still gets one Windows VM and one Linux VM. A device guest is an **extra** guest an environment requests on demand, for example "run this APK" or "run this app on iOS".
- This doc does not change `host.provider.vm`. That setting picks the provider for the Windows and Linux pair. Device providers are enabled by their own setting (section 7).
- This doc does not make Bazaar run macOS or iOS on anything but Apple hardware, and does not ship, document or support any workaround for that.

## 3. Apple hardware rule (plain statement)
Apple's macOS software licence allows macOS to run in a virtual machine only on Apple-branded hardware, with a limit on the number of virtual instances per Mac (two at the time of writing; the Virtualization framework enforces the same cap on Apple silicon, SOURCED secondary, UNVERIFIED on the target Mac). Xcode and the iOS Simulator are licensed for use on Apple-branded hardware. So:

1. The iOS and macOS modules run **only on a Mac**. They declare host requirements `os: macos` and refuse any other host at install and selection time (doc 50 section 5).
2. A Windows or Linux Bazaar server that wants iOS or macOS guests needs a **Mac node** (section 6). There is no emulation path and none will be built.
3. The setup wizard says this in one sentence before it offers either module, and the module page repeats it.
4. Counsel confirms the instance cap and the "software development and testing" wording for a company running these on the owner's own Mac before the first public release. Operators are responsible for their own licence compliance; the module only enforces the technical cap.

## 4. The shared abstraction: `Bazaar.Server.Vms.Devices.Abstractions`
Android, iOS and macOS fit the doc 16 lifecycle but differ from the Windows and Linux pair in four ways: the parent is an SDK system image, a simulator runtime or a restore image rather than a Bazaar golden disk; some have no guest agent; some are not isolated VMs at all; and the host may be another machine. One small abstractions project holds what the three share and nothing else:

```csharp
public enum DeviceGuestOs { Android, Ios, MacOs }

public sealed record DeviceProviderCapabilities(
    DeviceGuestOs GuestOs,
    IsolationLevel Isolation,          // HardwareVirtualised | HostProcess
    bool Save, bool Checkpoint, bool Restore,
    bool Headless,
    int MaxConcurrentInstances,
    bool GuestAgent,                   // Bazaar.Guest.Agent runs inside
    bool EgressEnforced,               // per-agent egress proxy can be made mandatory (doc 16 egress)
    bool ParentContentPinned,
    bool ScreenSource,                 // can supply frames to IGuestDisplay (doc 59)
    bool RemoteNode);                  // runs on a Mac node, not the primary server

public interface IDeviceControl            // what a provider offers beyond IVmBackend
{
    Task InstallAppAsync(VmHandle vm, DeviceAppPackage package, CancellationToken ct);   // APK, .app
    Task LaunchAppAsync(VmHandle vm, string appId, CancellationToken ct);
    Task<DeviceLogSlice> ReadLogAsync(VmHandle vm, DeviceLogQuery query, CancellationToken ct);
    Task<DeviceScreen> CaptureAsync(VmHandle vm, CancellationToken ct);                   // PNG
    Task SendInputAsync(VmHandle vm, DeviceInput input, CancellationToken ct);            // tap, key, text
}
```

- Each provider **also implements `IVmBackend`**, so the lifecycle state machine, per-VM locks, audit and reconciler of doc 16 apply unchanged. Operations a provider cannot do throw `NotSupportedException` and the lifecycle records nothing for a refused call (the doc 50 rule).
- `VmOs` gains `Android`, `Ios` and `MacOs` (additive). Existing `switch` expressions on `VmOs` must stay exhaustive; the architecture tests catch a missed one. `VmSpec` gains an optional `DeviceProfile` (device model, API level or runtime, screen size). The `vm.windows.*` and `vm.linux.*` sizing settings are unaffected.
- `IDeviceControl` is typed. No provider takes a shell string from a model. Each call builds a fixed argv from validated fields (package id, file path inside the agent's workspace share, key codes), the same rule as doc 16's exec path and doc 59's guest tools.
- The capability report is what the status page, the lifecycle service and the density governor read. Every value is backed by tested behaviour (doc 50 section 2).

## 5. The three providers

### 5.0 microVM (`Bazaar.Server.Vms.MicroVm`)
A Linux guest provider for many small, fast, disposable VMs, on a **Linux host with KVM**. It is a pair-style provider, not a device: it implements `IVmBackend` for `VmOs.Linux` only and does not use `IDeviceControl`. It is the optional "dense Linux" alternative to the KVM/QEMU module (#840).

| Item | Design |
|---|---|
| Monitors | Firecracker or Cloud Hypervisor, chosen by `vms.microvm.monitor` (default `firecracker`). One module, one `IMicroVmMonitor` seam with two adapters. Both are driven through their REST API over a per-VM Unix socket, never a shell string. |
| Host | Linux x64 or arm64 with `/dev/kvm`; host requirement feature `kvm` plus `microvm`. Not Windows, not macOS. |
| Parent | A kernel image and a root filesystem built from the doc 16 golden recipe, sealed and hash-pinned. A child is a copy-on-write file (reflink where the host file system has it, otherwise a sparse copy). `ParentContentPinned = true`. |
| Guest agent | Yes. `Bazaar.Guest.Agent` over `AF_VSOCK`, as doc 16 uses for Linux guests. |
| Save, checkpoint, restore | Snapshot and restore are supported by both monitors; `Save`, `Checkpoint` and `Restore` are true once the spike confirms them. UNVERIFIED. |
| Display | No graphics device, so no framebuffer. The doc 59 `guest` and `browser` sources work; the `hypervisor` source does not. `Headless = true`. |
| Isolation | Hardware-virtualised, with the monitor itself confined by its jailer or seccomp profile and run as an unprivileged user. |
| Egress | Per-VM tap device in its own network namespace, so `EgressEnforced` can be true on Linux; the egress module (#796) supplies the proxy. UNVERIFIED until the spike. |
| Limits | Linux guests only; no Windows guest, no GPU, no desktop session. |

### 5.1 Android (`Bazaar.Server.Vms.Android`)
Runs the Android Emulator from the Android SDK on the **primary server**. No Mac and no node.

| Item | Design |
|---|---|
| Host | Windows (x64) with the Windows Hypervisor Platform feature, Linux (x64) with `/dev/kvm`, macOS (Apple silicon, Hypervisor.framework). SOURCED (Android emulator acceleration docs). Windows Hypervisor Platform works alongside Hyper-V; the provider verifies it at probe, UNVERIFIED on the owner's PC. |
| Toolchain | A Deps module (doc 42) or an operator-supplied SDK. The provider needs `sdk_root` and `avd_home` as explicit settings and passes `ANDROID_HOME`, `ANDROID_SDK_ROOT` and `ANDROID_AVD_HOME` to every child process. It never relies on the user-profile default, so nothing is written under a home or system drive the operator did not choose. On the owner's PC the values are `V:\TOOL\android-sdk` and `V:\TOOL\android-user`. The provider refuses to start with either unset. |
| SDK licence | `sdkmanager --licenses` is a human acceptance, recorded once with the accepting person and the licence hashes in the audit log. The provider never accepts on anyone's behalf. |
| Parent | An SDK system image (for example `system-images;android-<api>;google_apis;x86_64`). Pinned by its package id, revision and the SHA-256 of its files; `ParentContentPinned = true`. A child is an AVD created with `avdmanager` from that image. |
| Control | `emulator -avd <name> -no-window -no-audio -no-boot-anim -port <p>` with a per-VM loopback port pair, and one **private adb server per VM** (`ANDROID_ADB_SERVER_PORT`) so one agent can never see another's emulator. The emulator console auth token stays in the per-VM home. |
| Headless | Yes (`-no-window`). |
| Save, checkpoint, restore | Emulator snapshots (`-snapshot`, `avd snapshot`). `Save = true`, `Checkpoint = true`, `Restore = true`. UNVERIFIED for the chosen images. |
| Guest agent | No. The channel is adb. `GuestAgent = false`; `IDeviceControl` maps to `adb install`, `am start`, `logcat`, `exec-out screencap -p` and `input`. |
| Display | `ScreenSource = true` through `screencap` and `input`; reported to `IGuestDisplay` as a `device` source (a follow-up edit to doc 59, section 3). |
| Concurrency | An operator setting, default 2. Emulator memory is the cost; the density governor (doc 59 section 8) treats Android guests like any VM. |
| Egress | `EgressEnforced = false` until the spike proves it. `-http-proxy` covers HTTP only, so it is not a boundary. See section 8. |

### 5.2 iOS Simulator (`Bazaar.Server.Vms.Ios`)
Drives `xcrun simctl` on a **Mac**. The iOS Simulator is **not a virtual machine**: simulated apps are macOS processes running against a simulated iOS runtime, and share the host kernel, file system and user account.

| Item | Design |
|---|---|
| Host | macOS with Xcode and its command line tools. Apple silicon or Intel. |
| Isolation | `Isolation = HostProcess`, reported plainly. The module therefore runs the whole Mac node as a dedicated unprivileged macOS user that holds nothing but simulator state and a workspace share. Never the owner's login account. |
| Parent | A simulator runtime (`xcrun simctl runtime list`), pinned by identifier and build. A child is a simulator device created with `simctl create` from a device type and a runtime; `simctl clone` where available (UNVERIFIED). |
| Control | `simctl boot`, `shutdown`, `install`, `launch`, `spawn`, `io <device> screenshot`, `terminate`, `delete`, `get_app_container`. `IDeviceControl` maps to these. Headless: yes, no Simulator window is opened. |
| Save, checkpoint, restore | Not supported by `simctl` as a supported call; the provider reports `Save = false`. A "restore" boots a cloned device. UNVERIFIED. |
| Guest agent | No (nothing runs inside the simulated OS). |
| Limits | Cannot run an unmodified App Store binary, only apps built for the simulator. No real push notification, camera, Face ID or most hardware. The module's page lists this. |
| Concurrency | An operator setting, default 2; memory is the limit. The Apple VM-instance cap does not apply to the Simulator. |

### 5.3 macOS VM (`Bazaar.Server.Vms.MacOs`)
Runs macOS guests with Apple's Virtualization framework on an **Apple silicon Mac**.

| Item | Design |
|---|---|
| Host | macOS 13 or newer on Apple silicon. (Intel guests are out of scope; UNVERIFIED which framework features need which OS version.) |
| Isolation | `Isolation = HardwareVirtualised`. |
| Parent | A macOS restore image (IPSW) fetched by `VZMacOSRestoreImage`, installed once into a sealed golden image (the doc 16 recipe, hash and read-only rules apply). A child is an APFS clone of the disk image (`clonefile`), so differencing needs no extra feature. UNVERIFIED on the target Mac. |
| Control | A small signed helper executable in the node, built against `Virtualization.framework` and carrying the `com.apple.security.virtualization` entitlement. Whether ad hoc signing is enough on the operator's own Mac, or a developer certificate is needed, is UNVERIFIED (spike). The helper is the only code that touches the framework; the module talks to it over a typed local channel. |
| Guest agent | Yes: `Bazaar.Guest.Agent` published for `osx-arm64` and baked into the golden image, on a virtio socket device (`VZVirtioSocketDevice`), the same role `AF_VSOCK` plays on Linux. |
| Save, checkpoint, restore | Saved machine state exists in the framework for recent macOS releases. UNVERIFIED for macOS guests; the report says `Save = false` until the spike passes. |
| Display | Through the framework's framebuffer or the guest's own capture tool (`screencapture`); `ScreenSource = true` once the spike passes. |
| Concurrency | **2**, hard cap (section 3). The setting may lower it, never raise it. |
| First boot | The macOS Setup Assistant needs a one-time human or scripted completion when the golden image is built. The recipe records how; this cannot be skipped. UNVERIFIED how much can be automated. |

## 6. Mac nodes
A Windows or Linux primary server cannot run section 5.2 or 5.3. A **Mac node** is the answer: a second, headless Bazaar process on a Mac that exists only to host these providers.

- **Process.** The node is the same one OS-agnostic server host (CLAUDE.md, "one OS-agnostic .NET build") started with `--role node`, built for `osx-arm64`. It loads only the modules the node's own manifest lists (here `Bazaar.Server.Vms.Ios`, `Bazaar.Server.Vms.MacOs` and their dependencies). It has no Postgres, no GC and no Vault. [PROPOSED; a `node` role does not exist yet.]
- **Link.** The node connects **out** to the primary server (no inbound port on the Mac) over the Conduit channel (doc 39), with mutual authentication by pinned keys: the node's identity key and the primary's key are pinned at install, and a mismatch fails closed. No pairing flow (owner decision, 2026-11-16).
- **Commands.** The primary sends only typed commands (`CreateChild`, `Start`, `Stop`, `Capture`, `Input`, `InstallApp`, a file transfer with hash check). The node accepts nothing else, never a shell string, never a path outside its jail. Frames and logs return over the same link.
- **Provider on the primary.** `Bazaar.Server.Vms.Ios` and `.MacOs` each ship a thin **node client** that implements `IVmBackend` and `IDeviceControl` by forwarding to the node, and a **node side** that does the work on the Mac. One project per provider holds both halves; the manifest says which half loads where. `RemoteNode = true` in the capability report.
- **Workspace share.** The agent's workspace reaches the node through the mounts module (doc 16 WP8) as a copy-in and copy-out transfer with hashes, not a network file share. A guest never sees the Soul folder, Passport or any credential (section 8).
- **Several Macs.** One node per Mac; the provider picks a node with free capacity. v1 supports one node; more is a follow-up.

## 7. Install, selection and "off until used"
- **Modules are installed, not bundled.** None of the three providers, the abstractions project nor the client module ships enabled. The setup wizard (doc 45) has an optional step "Mobile and Apple guests" with the Apple hardware sentence (section 3). The same choice is available later in the in-app admin panel and the web admin module (doc 51). Installing and removing follow doc 41 and doc 42 (removing keeps data and disables the module).
- **Host check.** A module refuses an unusable host with the reason (doc 50 section 5). Android declares `windows` and `linux` (x64) with feature `android-emulator` (the macOS host waits for the parked Apple work); iOS declares `macos` with `xcode-simulator`; macOS declares `macos`, `arm64` with `virtualization-framework`. This adds the `android-emulator` feature now, and `macos` with the Apple features later, to the known lists in `HostRequirements`, which is a `Bazaar.Contracts` change (schema stays at version 1; the lists are additive).
- **Not running until used.** Enabling a provider starts no emulator, simulator or VM and holds no port. A device guest starts when an environment requests it, stops after an idle timeout, and the provider's probe is a cheap file and feature check. The density governor (doc 59) counts device guests in its admission decision.
- **Selection.** `host.provider.vm` stays the pair provider. Device providers are listed in `vms.devices.enabled` (list of kinds, default empty), and a request for a guest OS whose provider is not enabled fails with a plain reason; there is no fallback to another provider.

Settings (all `vms.devices.*` entries follow the doc 16 and DECISIONS-LOG round 13 pattern: safe shipped default, audited change):

| Key | Type | Default | Applies | Who | Note |
|---|---|---|---|---|---|
| `vms.devices.enabled` | list | `[]` | install | operator | `microvm`, `android`, `ios`, `macos` |
| `vms.microvm.monitor` | enum | `firecracker` | install | operator | or `cloud_hypervisor` |
| `vms.microvm.max_concurrent` | int | 8 | live | operator | |
| `vms.microvm.state_dir` | path | (unset) | install | operator | where per-VM sockets and state live; empty means unset |
| `vms.devices.idle_stop_minutes` | int | 0 | live | operator | stop an unused guest; 0 disables, the shipped default until activity is reported (section 9.3) |
| `vms.devices.max_concurrent` | int | 2 | live | operator | all device guests together; the governor may lower it; 0 means no aggregate cap (section 9.3) |
| `vms.android.sdk_root`, `vms.android.avd_home` | path | unset | install | operator | required; no profile default |
| `vms.android.max_concurrent` | int | 2 | live | operator | |
| `vms.android.system_image` | string | unset | install | operator | pinned package id and hash |
| `vms.ios.max_concurrent` | int | 2 | live | operator | |
| `vms.ios.runtime_pin` | string | unset | install | operator | PROPOSED: pinned CoreSimulator runtime id; empty means the provider is not usable |
| `vms.macos.max_concurrent` | int | 2 | live | operator | may lower, never above 2 |
| `vms.macos.restore_image_pin` | string | unset | install | operator | PROPOSED: pinned restore image as `id:build:sha256`; empty means the provider is not usable |
| `vms.node.mac.endpoint`, `vms.node.mac.key_pin` | string | unset | install | operator | outbound link and pinned identity |

## 8. Security rules
These are invariants, not settings.
1. **Device guests hold no secrets.** No Soul mount, no Passport profile, no provider key, no cookie jar, and no account session (doc 14, doc 16). Until `EgressEnforced` is true for a provider, the lifecycle refuses to attach anything credential-bearing and marks the guest `hard-tainted` by default (doc 15). Apps under test use test accounts the human supplies.
2. **Egress is not assumed.** Emulator proxy flags cover only part of the traffic. A provider reports `EgressEnforced = true` only after a spike proves that every packet leaves through the per-agent egress proxy (doc 16, WP9), for example by a network namespace on Linux. Until then device guests are allowed no network, or only a host-loopback service the agent started, and the capability report says so.
3. **The iOS Simulator is a host process.** Its node runs as a dedicated unprivileged user with no access to the owner's files, and the module refuses to start if it detects it is running as the owner's login or as root.
4. **Node commands are typed and jailed** (section 6). A compromised guest cannot widen them. A node that fails its key check is refused, not warned about.
5. **Screens and logs are untrusted external content** (doc 59, rule 1). They taint the session that reads them.
6. **No privileged path.** The emulator and helper run unprivileged. The Mac helper's one entitlement is virtualization; nothing else is requested.
7. **Kill switch and audit.** The kill switch stops every device guest of an agent. Every lifecycle call and every `IDeviceControl` call writes an audit row with the provider kind, the guest id and the argv class, not pixels or logs.

## 9. Client module
`Bazaar.Client.Devices` (and `Bazaar.Client.Devices.Abstractions` only if another module needs its contract; otherwise one project) registers a pane that lists the enabled providers, shows their capability report and probe reasons, and lists each running device guest and its state. Start, stop and a screen view are follow-ups (section 9.1). It reads the server through one new wire request, `vms.devices.list` (section 9.1). It hides itself when no device provider is enabled. Avalonia.Headless tests cover the pane (CLAUDE.md). The Android client is a development console and shows the list only.


### 9.1 Wire request `vms.devices.list` (PROPOSED)
Doc 16 and the existing routes give a client no way to ask which device providers are on and which device guests run, so this adds one read-only request. It is a wire change, so it lands docs first (this section) and follows doc 44's and the wire contract's rules: a typed payload in `Bazaar.Contracts`, source-generated JSON, no new serializer.
- **Request type** `vms.devices.list`, payload `DeviceListRequest()` (empty record).
- **Build status (2026-12-13).** The wire types (`DeviceListWire.cs`, `WireTypes.DeviceList`, the codec samples and the schema lock, protocol minor 1.7, doc 02) are ported from PR #870 onto main. The server handler is not: it lands with `Bazaar.Server.Vms.Devices` (section 14), so a server answers `err unsupported` until then.
- **Reply** `DeviceListReply(Providers, Guests)`. `DeviceProviderInfo(Kind, GuestOs, Usable, Reason, Isolation, Headless, Save, Checkpoint, Restore, EgressEnforced, MaxConcurrentInstances, Running, RestartRequired?)` is the capability report of section 4 plus the probe result. `RestartRequired` (PROPOSED) is an optional trailing `IReadOnlyList<string>?`: the names of install settings changed since the provider's backend was built (section 9.2), null when none. It never carries values. Being optional and trailing, an older client still parses the reply; the Devices pane shows a "restart required" note under the provider row. `DeviceGuestInfo(VmId, Kind, GuestOs, State)` has no agent name, port, path or screen content.
- **Who may call it:** the owner principal only. Any other principal gets `not_found`, as the Orrery list does, so a company's device usage is not disclosed.
- **Only enabled providers appear.** An install with `vms.devices.enabled` empty returns two empty lists, and the client hides the pane.
- **Server side:** a new module `Bazaar.Server.Vms.Devices` (component `vms-devices`) holds the handler, the `DeviceProvidersComponent` that registers the `vms.devices.*`, `vms.android.*` and `vms.microvm.*` settings through `ISettingContribution`, and registers the setup step of section 7. Providers implement `IDeviceProviderCatalogEntry` (in the device abstractions) to report themselves; the module only reads them.
- **Screen view is not in v1 of the pane.** A client screen view needs its own request and a decision about how pixels, which are untrusted and may hold secrets (section 8, rule 5), reach a human. It is a follow-up and a separate section.

### 9.2 Backend routing and the provider selector (PROPOSED)
Doc 16's lifecycle takes one `IVmBackend`, and the pair selector reads a fixed candidate list. Several providers must coexist (Hyper-V and KVM when they land, Android, microVM; Windows Sandbox was dropped for agent VMs on 2026-12-10), each an optional module with no one-per-role limit. This section says how a VM reaches the backend that owns it.

**Contribution.** Each provider module registers one `IVmBackendSource` (in `Bazaar.Server.Vms`) through DI: its `Kind`, the guest OSes it runs, its `Placement` (`Pair`: may serve doc 16's Windows and Linux pair; `OnDemand`: an extra guest that `vms.devices.enabled` must list), a `Preference` number, and `GetCurrentAsync`, which returns the backend for the next operation, whether it is usable now, and a plain reason when it is not. A source that is also an `IVmProvider` (probe, and `ICapacityLimitedProvider` where it has a cap) can be a pair candidate. No list of providers is written in the host; a module that is not installed simply contributes nothing.

**Pair selection.** `host.provider.vm` (`Bazaar:Providers:Vm`) keeps its doc 03 meaning: `none`, `auto` or a kind. The candidates are the registered `Pair` sources that are `IVmProvider`s, ordered by `Preference` (lower first) and then by kind (ordinal), so the order is the same on every start. Shipped preferences: Hyper-V and KVM 100, Windows Sandbox 900 (last resort), on-demand providers 500. `ProviderSelector` then applies the existing rules: the probe runs `HostCompatibility.Check` against the module's `HostRequirements`, a capacity-limited provider below `ProviderRequirements.AgentPairConcurrency` is unusable for the pair, `auto` takes the first usable candidate, and an explicit kind that is missing or unusable fails startup. The selected kind is the pair route for every pair OS it runs.

**Routing rule (new VM).** The lifecycle asks the router before it writes the row:
1. The request names a kind (`EnvironmentVmRecord.ProviderKind`): that source must be registered and run the guest OS; an `OnDemand` source must be listed in `vms.devices.enabled`; it must be usable now. Any miss is a refusal with the reason.
2. No kind, Windows or Linux guest: the selected pair kind, if it runs that OS. With no pair provider the create is refused. A microVM is never used silently for a Linux guest; it must be named.
3. No kind, any other guest OS (Android): the first enabled `OnDemand` source for that OS in preference order. If that one is unusable the create is refused with its reason; the router does not try the next one.

There is never a silent fallback to another provider, and so never to a weaker isolation. A refusal is the lifecycle's normal `Refused` result with reason `NoProvider` and a plain detail; no row is written and no backend is called.

**Routing rule (existing VM).** The row's `provider_kind` names the source. A row from before this change has no kind: it routes to the pair kind if that runs its OS, else to the single registered source that runs its OS, else it is refused. The enabled list is not checked for an existing VM, so a disabled provider can still stop and retire its guests. A kind whose module is no longer installed is refused with the reason; the row is left as it is.

**Pinning.** Each VM is pinned in memory to the backend object it was created on (or first routed to) until it is retired. A source may hand out a new backend object later; pinned VMs keep the old one. Backends keep their per-guest state in memory, so this also holds after a stop: a stopped guest belongs to the object that created it.

**Capacity.** A capacity-limited pair candidate is checked at selection (doc 50). An on-demand backend enforces its own `max_concurrent` at start and refuses past it; the router does not count. `vms.devices.max_concurrent` (all device guests together) is enforced by the lifecycle at start (section 9.3).

**Live settings.** The settings store has no change notification, so each provider source keeps a short-lived cache (5 seconds) with a generation number that bumps when an applied value changes; `Invalidate()` forces the next read. Reads are async (`RefreshAsync` before a listing or a route); a synchronous accessor reports the last loaded state and never blocks on the store. Each key follows its "Applies" column in section 7:
- **live** (`vms.android.max_concurrent`, `vms.microvm.max_concurrent`): applied to the existing backend object on the next refresh. A new cap affects only new starts. Lowering it below the running count stops nothing; further starts are refused until enough guests stop. The backend object is not rebuilt, so port allocation and the running count stay correct.
- **install** (`vms.android.sdk_root`, `avd_home`, `system_image`, `vms.microvm.state_dir`, `monitor`, and the configuration-file paths): read when the backend is built. While no backend exists (a key is unset or invalid) they are re-read on each refresh, so finishing the configuration takes effect without a restart. Once a backend exists they apply only after a restart, so a running guest never loses the SDK, image or state folder it started from. **Restart-required warning (PROPOSED):** on each refresh with a backend built, the entry compares the install setting values the backend was built from with a fresh read and lists the keys that differ in `RestartRequiredKeys` (on `IDeviceProviderCatalogEntry`, and on `vms.devices.list` as `RestartRequired`). It logs one structured warning per key that newly differs, naming the key and the provider kind and never the value, since paths and images may be sensitive. A key set back to its built value leaves the list, so a later change warns again. Only settings keys are compared: the configuration-file paths are not settings, have no store to re-read, and are not detected. `vms.devices.enabled` is read on every listing and route, so it is not a restart key. Detection happens at the next refresh (no change notification), at most the cache interval late.
- `vms.devices.enabled` is read on each listing and each new-VM route. `vms.devices.idle_stop_minutes` and `vms.devices.max_concurrent` are read live by their consumers (section 9.3).

**Migration.** `components/vms/0003_vm_provider_kind.sql` adds a nullable `environment_vm.provider_kind` (lower-case kind, at most 64 characters). Existing rows keep null and route by the legacy rule above. `EnvironmentVmRecord` gains an optional trailing `ProviderKind`, so existing callers compile unchanged. The single-backend constructors of `VmLifecycleService` and `VmReconciler` stay and route every VM to that backend.

**Containment.** The agent pauser asks the lifecycle whether each VM's own backend can save state (`SupportsSaveStateAsync`) instead of reading one global backend. With no source registered the pauser stays the fail-closed one.

**Tests.** Router: each routing rule and refusal, ordering, the enabled gate, legacy rows, pinning, duplicate kinds. Lifecycle: create writes the routed kind, a refusal writes no row, two backends serve two VMs, an unknown kind is refused without a backend call. Sources: a live cap change reaches the same backend without a rebuild, an install key change does not rebuild a built backend, an unconfigured source becomes usable when configured, the cache honours its interval and `Invalidate()`. Pair selection: candidates from DI in preference order. All with fakes; no emulator, monitor or Postgres.

### 9.3 Density and device caps (PROPOSED)
Section 7 says the density governor counts device guests and that `vms.devices.max_concurrent` and `vms.devices.idle_stop_minutes` apply to all device guests together; section 9.2 left both without a consumer. This section wires the lifecycle to the governor (doc 59 section 8, item 1) and gives both keys their consumer. A *device guest* is a VM whose provider source is `OnDemand` (section 9.2): Android and microVM today, iOS and macOS when they land. Pair VMs (doc 16's Windows and Linux pair) are never device guests.

**Admission before every start.** `VmLifecycleService.StartAsync` (from Stopped, Saved or Restored) asks the governor before it calls the backend, for every VM, device guests included. The governor is optional: a host that registers no `vm-density` component passes none, and starts go straight to the backend as before.
1. The lifecycle reads the row and refuses an unknown VM, a forbidden transition or a missing provider first, without asking the governor.
2. It builds `DensityVm(VmId, AgentId, Os, MemoryMb)`. Memory is the row's `memory_mb`, the same value the backend received in its `VmSpec` at create. The OS maps `windows` to `Windows`, `linux` to `Linux` (a microVM guest is a Linux guest) and `android` to the new `DensityGuestOs.Android`.
3. `AdmitAsync` runs before the VM's operation lock is taken, so a queued start never holds a lock that a save chosen by the governor might need. The lifecycle then takes the lock and re-checks the state; a change in between disposes the ticket and returns the usual `StateChanged` refusal.
4. After a successful backend start the lifecycle calls `ConfirmStartedAsync`. A backend exception, a refusal or a cancellation disposes the ticket, so the reservation is released.
5. An admission failure (`QueueTimeout`, `QueueFull`, `TooLargeForHost`) is a normal `Refused` result with the new reason `Capacity` and a plain detail; no backend is called and the row does not change.
6. After a stop, save or retire is recorded, the lifecycle calls `NotifyMemoryChanged()` so queued requests are re-planned at once.

**Save order for device guests.** The governor's save order (doc 59 section 8) gains a third rank: idle Windows VMs first, then Linux, then Android. A guest is a save candidate only when its own backend can save state (`SupportsSaveStateAsync`), so a device backend that cannot save is never chosen. A microVM reports no save until spike S-MVM, so it is never saved.

**Directory and control adapters.** A new module `Bazaar.Server.Vms.Density` adapts the lifecycle to the governor's ports, so `Bazaar.Server.VmDensity` keeps no reference to `Bazaar.Server.Vms`:
- `IDensityVmDirectory` lists the VMs whose row is Running (`VmLifecycleService.ListRunningAsync`), each with `CanSaveState` from its own backend and a `VmActivity`. Activity comes from an optional `IVmActivitySource` in `Bazaar.Server.Vms`: exec, terminal and browser flags are false when no source reports them, and `LastUsedAt` is the later of the source's last use and the row's last state change (the last start or resume).
- `IDensityVmControl.SaveAsync` calls the lifecycle's `SaveAsync`, which routes to the VM's own backend; a refusal is thrown so the governor records `save-failed` and skips that VM for a while.
- The host registers both only when an `IDensityGovernor` is registered, after the components have registered. They reach the lifecycle lazily, which breaks the lifecycle, governor and adapter construction cycle.

**`vms.devices.max_concurrent` (live).** Enforced by the lifecycle at start, for device guests only. Before admission it counts the device guests whose row is Running plus device starts in flight; when that count has reached the cap, the start is refused with reason `Capacity` and the detail "vms.devices.max_concurrent (N) device guests are already running". Counting and reserving are serialised, so two concurrent starts cannot both take the last slot. The value is read from the settings store on every device start, so a change needs no restart. Lowering it below the running count stops nothing; further device starts are refused until enough guests stop. `0` (or less) means no aggregate cap; each provider's own `max_concurrent` still applies. Create does not count: a created guest is Stopped and holds no memory. The governor may still refuse a start under the cap (memory first), which is how "the governor may lower it" (section 7) works; the setting is never rewritten.

**`vms.devices.idle_stop_minutes` (live).** A hosted sweep in `Bazaar.Server.Vms.Devices` runs once a minute. It reads the key on each pass; `0` disables the sweep. Each running device guest that is not busy (no exec, terminal or browser session, the same `VmActivity` signals as the governor) and whose `LastUsedAt` is at least that many minutes ago is stopped gracefully through the lifecycle. A busy guest is never stopped. Each stop writes an audit entry `vms.devices.idle_stop` (VM id, provider kind, idle minutes; no agent name, path or screen content) and a log line; a refused or failed stop is logged and retried on the next pass. Pair VMs are never stopped by this sweep (doc 16's idle save covers them).

**Settings change.** Both keys now accept `0` (section 7 table): `vms.devices.max_concurrent` 0 to 64 and `vms.devices.idle_stop_minutes` 0 to 1440. The shipped defaults are 2 and 0 (idle stop off). The default is 0, not 10, because no producer reports guest activity yet (exec, terminal, browser, device control), so a 10-minute default would stop a guest an agent is driving; an operator can turn it on, and the default moves to 10 when a producer lands.

**Tests.** Lifecycle: admission before the backend start, confirm on success, dispose on a backend failure and on a refusal after admission, each admission failure mapped to `Capacity`, no governor means no call, the device cap counted across two providers, a live cap change, `0` means no cap, a pair VM is never counted, two concurrent starts cannot both take the last slot. Planner: Android ranks after Linux. Adapters: running VMs listed with their backend's save support and activity defaults, save routed to the right backend, registered only with a governor. Sweep: stops an idle device guest, never a busy one or a pair VM, honours `0`, reads the key live, audits each stop. All with fakes.

## 10. Work packages
Each is its own module project with tests. The abstractions and node client come first; the three providers follow in parallel. All code uses fakes for the host (`IAndroidHost`, `ISimctlHost`, `IMacVmHelper`, `IMacNodeLink`) so cloud CI makes no emulator, Xcode or Apple calls, as doc 50 does for Windows Sandbox.

| # | Work package | Depends on |
|---|---|---|
| 1 | `Bazaar.Server.Vms.Devices.Abstractions`: types, capabilities, `IDeviceControl`, argv builders and validators, `VmOs` and `VmSpec` additions | doc 16 lifecycle |
| 2 | `HostRequirements` additions (`macos`, new features) and tests | doc 50 |
| 3 | `Bazaar.Server.Vms.Android`: backend, AVD and emulator argv, per-VM adb, fake host, capability report | 1, 2 |
| 4 | Android real host adapter (`avdmanager`, `emulator`, `adb`) and the gated integration test category `Android` | 3 |
| 5 | Node link contract and the `--role node` host composition | 1, Conduit (doc 39) |
| 6 | `Bazaar.Server.Vms.Ios`: client half, node half, `simctl` adapter | 1, 2, 5 |
| 7 | `Bazaar.Server.Vms.MacOs`: client half, node half, helper protocol | 1, 2, 5 |
| 8 | macOS helper executable (Swift or .NET interop) | 7, spike S-MAC |
| 9 | `Bazaar.Client.Devices` pane | 1 |
| 10 | Display source `device` in `Bazaar.Server.VmDisplay` | doc 59, 1 |
| 11 | Setup wizard step and admin-panel toggles | doc 45, doc 51 |
| 11a | `Bazaar.Server.Vms.MicroVm`: backend, `IMicroVmMonitor` with Firecracker and Cloud Hypervisor adapters, fake monitor, capability report | 1, 2 |
| 12 | Doc updates: README index, doc 16 and doc 59 cross-references, `BAZAAR-COMPONENTS.md` | this doc |

## 11. Spikes (the owner's machines measure)
- **S-AND (owner's PC, Windows):** the emulator under the Windows Hypervisor Platform with Hyper-V enabled, with the SDK at `V:\TOOL\android-sdk` and AVDs at `V:\TOOL\android-user`, nothing on the system drive. Measure boot time, memory per instance, snapshot save and restore, headless screenshot and input, and whether a network namespace or firewall rule can make egress mandatory.
- **S-MVM (Linux, KVM):** Firecracker and Cloud Hypervisor boot time, memory per VM, snapshot restore, vsock, a tap in a network namespace with mandatory egress.
- **S-AND-LNX (Linux, KVM):** the same on a KVM host, plus the egress enforcement test.
- **S-SIM (a Mac):** `simctl` lifecycle, headless screenshot, a clone, the unprivileged-user setup.
- **S-MAC (an Apple silicon Mac):** restore image install, an APFS-clone child, boot, the virtio socket and a `Bazaar.Guest.Agent` for `osx-arm64`, saved state, signing and entitlement requirements, the two-VM cap, Setup Assistant automation.
- **S-NODE (a Mac plus the primary server):** outbound link, key pin and fail-closed behaviour, a hash-checked file round trip.

## 12. Questions for the owner
1. **Mac node.** Is a second headless Bazaar process on a Mac (section 6) acceptable for iOS and macOS, given "the server does all compute"? *Recommend* yes: Apple's terms leave no other legal route. The alternative is to ship Android only and park iOS and macOS until a Mac is available.
2. **Do you have a Mac, and which?** The spikes S-SIM, S-MAC and S-NODE need Apple hardware. Apple silicon is assumed for macOS guests.
3. **Device guests with no network until egress is proven** (section 8, rule 2). *Recommend* yes. Agents can still build, install, run and screenshot an app that talks to a service on the host.
4. **SDK licence acceptance** (section 5.1): a human accepts the Android SDK licences once and the audit log records it. *Recommend* yes.
5. **microVM monitor default.** *Recommend* Firecracker first, Cloud Hypervisor second.

## 13. Conflicts
- Doc 16 names `IVmBackend` as the only backend interface and `VmOs` as Windows or Linux. This doc extends both additively; it does not replace either.
- Doc 16 and `CLAUDE.md` say "the server does all compute". Section 6 adds a node role for hardware the primary server cannot be. Owner question 1 covers it.
- Doc 50 fixes the known host-requirement lists. Section 7 adds to them.
- Doc 59 lists three display sources. Work package 10 adds a fourth, `device`; doc 59 itself stays unedited here because its PR is open (#851).

## 14. Build status
Ported from #870 onto main (2026-12-13, port map rows 1 and 12): `Bazaar.Server.Vms.Devices.Abstractions` (capabilities, `DeviceInput`, `IDeviceControl`, `DeviceIdentifiers` validators, `IDeviceProviderCatalogEntry`) and `Bazaar.Server.Vms.MacNode.Abstractions` (`IMacNodeLink`, `UnlinkedMacNodeLink`, `InMemoryMacNodeLink`, `MacNodeRules`) are on main as leaf contract projects with tests and API snapshots. Nothing else in this section is on main yet: the rest of this section describes #870, which was closed unmerged and is being ported unit by unit. `InMemoryMacNodeLink` is a fake for tests and parked modules and is never registered in production composition. The test that checks the `macos` host and Apple features against the `HostRequirements` vocabulary is back with the core-seams port below.

**Core seams ported from #870 (2026-12-13, port map row 3).** On main now: `VmOs.Android`, `VmOs.Ios` and `VmOs.MacOs` (`Bazaar.Server.Vms`) with their database text; the vms migrations `0004_device_guest_os.sql` (`android`) and `0005_apple_guest_os.sql` (`ios`, `macos`) in `Bazaar.Server.Vms.Postgres` (the PR's `0003_vm_provider_kind` is not ported: main's `0002_vm_backend_key` replaces it); `DensityGuestOs.Android`, `.Ios` and `.MacOs` (API 1.1.0), ranked after Windows and Linux in the save order; and in `HostRequirements` the `macos` host OS and the features `android-emulator`, `microvm`, `xcode-simulator` and `virtualization-framework`. A device OS is refused, never treated as Linux: starting one through the lifecycle is refused by the start-guard path, the agent-VM directory and the guest open targets skip it (they know Windows and Linux guests only), and the KVM and Hyper-V backends refuse to create one.

Not on main (checked 2026-11-30), except the two projects above. PR #870 reported these as built on 2026-11-19, but none of the projects named below exist on `main`: `Bazaar.Server.Vms.Devices.Abstractions`, `Bazaar.Server.Vms.Android` (backend, argv builders, host seam, fake-host tests), and `VmOs.Android` with the vms migration `0002_device_guest_os.sql` and the `android-emulator` host feature (the last two are now ported, see the core-seams paragraph). Also reported (not on main): `Bazaar.Server.Vms.MicroVm` backend on a fake monitor (save, checkpoint and restore report unsupported until spike S-MVM). Also built: the Android SDK adapter (WP4), the Firecracker and Cloud Hypervisor adapters (WP11a), `Bazaar.Server.VmDisplay.Devices` (WP10, `Device` display source and `IDeviceDisplay` port) and `Bazaar.Server.Vms.Devices.Setup` (WP11, validator and setup step). Also built (PROPOSED section 9.1): the `vms.devices.list` wire types in `Bazaar.Contracts`, `Bazaar.Server.Vms.Devices` (component `vms-devices`: owner-only handler, the `vms.*` settings contribution, the setup step registered, the component in `HostComponents.All`), `IDeviceProviderCatalogEntry` on the Android and microVM backends, and `Bazaar.Client.Devices` (list-only pane, hidden when no provider is enabled). The Windows head now supplies the pane's wire source (a `DeferredWireRequester` set to the chat session's connection once the session has started; the pane refreshes then and hides while there is no connection or on a refusal). Also built: catalogue registration. `AndroidComponent` (`vms-android`) and `MicroVmComponent` (`vms-microvm`) are in `HostComponents.All` and register lazy catalogue entries, so `vms.devices.list` reports them. An entry reads `vms.android.*` or `vms.microvm.*` (and the `Bazaar:Vms:Android` and `Bazaar:Vms:MicroVm` configuration sections for monitor, kernel, rootfs and image paths) on first use, once per process; an unset value reports Usable=false with a reason and never throws. The Android entry uses the SDK adapter, and the microVM entry the Firecracker or Cloud Hypervisor adapter with a Linux host-facts probe (`/dev/kvm` and the monitor binary). Install-from-workspace stays unavailable until the mounts module supplies an `IAndroidWorkspace`. Also built (PROPOSED section 9.2): `IVmBackendSource`, `VmBackendRouter` and `IVmProviderGate` in `Bazaar.Server.Vms`; `VmLifecycleService` and `VmReconciler` route each VM through the router (their single-backend constructors stay); migration `components/vms/0003_vm_provider_kind.sql` and `EnvironmentVmRecord.ProviderKind`; the refusal reason `NoProvider` with a detail; `VmLifecycleService.SupportsSaveStateAsync`, which the agent pauser now uses per VM. The Android and microVM entries share `DeviceProviderEntry<TBackend>` in `Bazaar.Server.Vms.Devices` and register as `IVmBackendSource` (and are `IVmProvider`s), so the lifecycle can create and start their guests; the async refresh replaced the sync-over-async first read, `max_concurrent` is live on the same backend object (`SetMaxConcurrent`), and the install keys are re-read only while no backend exists. Also built: restart-required detection for install settings changed after the backend was built (`RestartRequiredKeys`, one key-only log warning per changed key, the optional `RestartRequired` field of `DeviceProviderInfo`, and the pane note). `DeviceProvidersGate` answers from `vms.devices.enabled`. `WindowsSandboxBackend` is its own source (pair, last resort). The host builds the pair candidates from DI (`VmsCompositionExtensions.PairCandidates`) instead of `WindowsProviders.VmCandidates`, which is removed. Also built (PROPOSED section 9.3): `VmLifecycleService.StartAsync` admits every start through an optional `IDensityGovernor` (confirm on success, dispose otherwise, admission failures as the new refusal reason `Capacity`) and tells it when a stop, save or retire frees memory; `DensityGuestOs.Android` with Android ranked last in the save order; `VmLifecycleService.ListRunningAsync`, `IVmActivitySource`, `IDeviceGuestPolicy`, `IEnvironmentVmStore.ListNonRetiredAsync` and `IVmBackendRouter.IsOnDemand` in `Bazaar.Server.Vms`; the module `Bazaar.Server.Vms.Density` (`LifecycleDensityVmDirectory`, `LifecycleDensityVmControl`, `AddVmDensityLifecycleAdapters`, which the host calls after the components and which registers nothing without a governor); `vms.devices.max_concurrent` enforced at start across all on-demand providers (`DeviceGuestSettingsPolicy`, read live); and the idle-stop sweep (`DeviceIdleStopSweeper` and the hosted `DeviceIdleStopService` in `Bazaar.Server.Vms.Devices`, audit kind `vms.devices.idle_stop`). Both keys now accept 0. The host registers no `vm-density` component yet, so the governor path is wired but inactive until one is added, and no module reports activity to `IVmActivitySource` yet, so the idle stop counts from a guest's last start or resume. Not built yet: `vms.devices.max_concurrent` and `vms.devices.idle_stop_minutes` have no consumer, the Android head has no chat session and so no wire connection to give the pane (it stays hidden there), the Linux head registers no panes, and the client screen view.

Reported against fakes, not on main (work packages 5 to 7, no Mac involved): `Bazaar.Server.Vms.MacNode.Abstractions` holds the Mac node link contract (`IMacNodeLink`: connect state, create, launch, stop, delete, typed run-command, screenshot), `UnlinkedMacNodeLink` (the default when nothing else is registered) and `InMemoryMacNodeLink` (the fake: it enforces the connected state, the typed-command validators and Apple's two-VM cap); it states the Apple rule in code (`MacNodeRules`: iOS and macOS guests run only on Apple hardware, through a Mac node). `Bazaar.Server.Vms.Ios` (+ `.Abstractions`: the CoreSimulator id validators) is the iOS Simulator backend over the link: `IVmBackend` and `IDeviceControl`, `HostProcess` isolation, no save, checkpoint or restore, `RemoteNode = true`, and a node that runs as the owner's login or root is refused. `Bazaar.Server.Vms.MacOs` (+ `.Abstractions`: the restore image pin and the two-instance cap) is the macOS VM backend over the link: hardware-virtualised, hard cap of two (the `vms.macos.max_concurrent` setting may lower it, never raise it; the node's own cap also applies), guest agent, and no save, checkpoint, restore, screen capture or input until spike S-MAC passes. Both components (`vms-ios`, `vms-macos`) are in `HostComponents.All`, register catalogue entries and backend sources like Android, and are off until `vms.devices.enabled` lists them. With no Mac node linked an entry reports Usable=false with the reason "no Mac node linked"; a node that connects later makes it usable without a restart. The runtime and restore image pins are the PROPOSED install settings `vms.ios.runtime_pin` and `vms.macos.restore_image_pin` (section 7), read through the setting store when the backend is built; the iOS device type is the shipped default and the golden image version id is derived from the pin. Without a pin the entry is not usable and says so. Also added: `VmOs.Ios` and `VmOs.MacOs` with migration `0004_apple_guest_os.sql`, `DensityGuestOs.Ios` and `.MacOs` (ranked with Android in the save order), the `macos` host operating system and the `xcode-simulator` and `virtualization-framework` host features in `HostRequirements`, the settings `vms.ios.max_concurrent`, `vms.macos.max_concurrent`, `vms.node.mac.endpoint` and `vms.node.mac.key_pin` (the last two are read by the future real link, not by the providers), and the setup validator accepting `ios` and `macos` when the node settings and the module are in the plan. Not built: the real Mac node link over Conduit and the `--role node` host composition (work package 5 beyond the contract), the node halves and the `simctl` adapter (work package 6), the macOS helper and its protocol (work packages 7 and 8), and the spikes S-SIM, S-MAC and S-NODE. A guest on a Mac node is counted against the primary server's memory by the density governor until the governor learns about remote nodes (open).
