# Bazaar Components

Status: PROPOSED (owner direction 2026-10-30: "make EVERYTHING modular. make EVERYTHING a Bazaar Component rather than hard coded"). Builds on `docs/design/MODULARITY-AUDIT.md`, which records the gap. This document is the model. Doc 03 (composition root), doc 05 (gateway), doc 20 (engine adapters) and doc 27 (client panes) are amended to this model when it is DECIDED.

## 1. Scope

Every capability the server or a client offers is a **Bazaar Component**, including base-app functions: GC log, Kanban, Vault, agents, gateway, settings, memory, Constellation, Interrupts, Calendar, WorkLife, Council, Skimmer, Org, Souls, the FreeLLMAPI provider and sidecar, Postgres management, the Identity Service, and client panes. Nothing is hard-coded into the host except the **kernel**: the component runtime, configuration binding, the database connection, the migration runner, the wire transport and the status listener. The kernel is small and is itself the first component (see section 9).

Terms used below:

- **Component**: a unit with a manifest, an entry point that registers its services, its own data (migrations), and a contract surface other components may use.
- **Contract**: the public types another component may reference. A contract lives in a component's `*.Abstractions` project (or in `Bazaar.Contracts` for wire types). Contracts never reference implementation code.
- **Kernel**: the host runtime. It loads components, orders them, runs their registration and migrations, and enforces the rules in section 6.

## 2. The manifest

Every component declares one manifest. In code (first-party) it is a static `ComponentManifest` on the component type. For a third-party component (section 8) the same fields come from a file, `bazaar-component.json`.

| Field | Meaning |
|---|---|
| `id` | Lowercase kebab-case segments, optionally joined by dots to group related components (owner, 2026-12-09, card answer "Allow dots in ids"). Unique per install, stable across versions, at most 64 characters (for example `kanban`, `freellmapi`, `postgres-managed`, `git.libgit2.history`). Each segment starts with a letter; no `_`, no leading or trailing `-` or `.`. The migration namespace replaces `.` with `__` and `-` with `_`, which stays one-to-one. |
| `version` | SemVer of the component. Its contracts follow SemVer. |
| `kind` | `kernel`, `feature`, `provider`, `adapter`, `client-pane`. |
| `dependsOn` | Component ids it needs. Each entry may carry a version range. |
| `provides` | Contract names it implements, for example `provider:search`, `gateway:adapter:openai_chat`. |
| `requires` | Host capabilities it needs, for example `database`, `secrets`, `service-host`. Kernel-provided only. |
| `migrations` | Its migration namespace (section 5). |
| `settings` | Settings keys it reads, with safe defaults (doc 03 configurability rule). |
| `trust` | `first-party` (compiled in) or `third-party` (section 8). Default for first-party components. |
| `process` | `in-process` (default) or `out-of-process` (section 7). |
| `enabledByDefault` | PROPOSED. `true` (default) or `false`. The state when the operator has set no `Bazaar:Components:<id>:Enabled` value (section 3). A `false` component is optional: shipped in the build, off until switched on. Not allowed on `kind: kernel` or on a component another default-on component depends on. |

### 2.1 Module sides (owner, 2026-11-16)

A feature that has a server part and a client part is **two modules**, never one module with both halves. The server half is `Bazaar.Server.<Name>` and the client half is `Bazaar.Client.<Name>`, for example `Bazaar.Server.Constellation` and `Bazaar.Client.Constellation`. Each half has its own manifest, version, `kind` and migrations, and its own `Abstractions` project where another module needs it. The halves talk only through public contracts in `Bazaar.Contracts` (wire messages) or in the module's `.Abstractions` project, never by referencing each other's internals.

- A client module may depend on server contracts (wire types). It never depends on a server module's implementation.
- A feature with no client surface has only the server module, and the reverse holds for a client-only feature.
- A client module may depend on a shared client-side module that is not part of any one feature. The Constellation renderer (`Bazaar.Client.Constellation.Renderer`, the Vulkan renderer with a Skia fallback) is the first case. It is a standalone, shared module that other modules depend on through its contract (for example RyuseiFuda, and later other CDAX projects). It is not a sub-part of Constellation. It is internal today and will later become an externally imported dependency, with a Bazaar-free core plus an adapter in its own repo. Its manifest identity does not change when that happens.

The manifest is data. The kernel reads it before it runs any component code, so a bad graph fails at startup with a clear message.

### 2.2 Module facts live in the manifest (owner principle, 2026-11-30; PROPOSED as a rule)

The owner's module principle: everything is a module, modules may depend on each other in both directions, and every module works as far as it can without its dependencies. The facts that describe a module therefore sit in its manifest and nowhere else:

- `Description` and `Tags` (what it is for, how to group it). Checked by `ManifestMetadataTests`.
- `DependsOn` for what it cannot start without, `SoftDependsOn` for what it uses when present. A module that resolves another module's service (`GetRequiredService`, `GetService` and their siblings) names that module's component in one of the two lists. The default is soft: the module degrades without the other one. Soft edges never reorder or block start, may form cycles and may point at a component that is not installed. No rule forbids mutual dependencies. Checked by `ModuleFactsTests` (the server host project is the composition root and is exempt from the scan until its own components move out).
- `SingleOwnerSeams` for the extension points it owns alone (checked by `SingleOwnerSeamTests`; there is no side list).

### 2.2a One manifest type (PROPOSED, 2026-11-30, coordinator proposal, owner decision pending)

Three record types are called a module manifest today, and each describes a different part of the same module:

| Type | Where | What it holds |
|---|---|---|
| `ComponentManifest` | `Cdax.Core` | Id, version, kind, `DependsOn`, `SoftDependsOn`, `Provides`, `Description`, `Tags`, `SingleOwnerSeams`, `Family`, `DataAuthority`. The runtime graph the host loads. |
| `ModuleManifest` | `Bazaar.Contracts/Modules` (docs 41 and 41b) | The client pane module: pane kinds, commands, setting keys, capabilities, isolation, host requirements, dependencies. |
| `ModuleManifest` | Kodo, `Cdax.Kodo.Manifest` (doc 46) | The on-disk file: name, kind, kodo contract, dependencies, health budgets, probes, runbooks, permissions, signature. |

Proposal (option 1 of three; the other two were "keep Kodo's file type as the owner" and "keep all three and map between them"): `ComponentManifest` is the single manifest type, because it is the one the host already loads and the one section 2.2 says holds every module fact. The other two stop being separate concepts:

1. **Client pane facts** (pane kinds, commands, setting keys, capabilities, isolation, host requirements) become optional fields of `ComponentManifest`, grouped in one `Client` section. `Bazaar.Contracts.ModuleManifest` and its validator stay as a read-only projection of that section until the client modules move, then are removed. This needs the owner's say because docs 41 and 41b place the client manifest in `Bazaar.Contracts`.
2. **Kodo file facts** (health budgets, probes, runbooks, permissions, signature) become optional fields in one `Health` and one `Trust` section. Kodo's loader reads the manifest file and produces a `ComponentManifest`; the Kodo file type is internal to the loader. A module with no file still gets a default manifest, as today.
3. **Absent sections degrade, never fail** (section 4.3): a module with no `Client` section has no panes; a module with no `Health` section gets the manifest default health.

Not changed by this proposal: the manifest stays in `Cdax.Core` (no feature code in Core; the new fields are data), the wire format of the existing manifest file stays readable, and `ManifestMetadataTests` keeps checking `Description` and `Tags`.

Open for the owner: whether the client manifest may move out of `Bazaar.Contracts`; whether signature and permissions belong in the manifest at all or in a separate trust file (doc 37 S-B3 is open on the signing key).

### 2.3 Distribution manifests (PROPOSED)

The list of modules a program ships is data, not C#. Each program has a `distribution.json` embedded in its project: `bazaar-server` (`src/Bazaar.Server.Host/Composition/`), `bazaar-client-windows`, `bazaar-client-linux` and `bazaar-client-android` (the root of each head). The TUI heads carry no pane list; their one composed component (`OpsPortsComponent`, in `ServerTuiWiring`) is not in a manifest yet.

```json
{ "program": "bazaar-server", "entries": [ { "type": "Bazaar.Server.Souls.SoulsComponent", "assembly": "Bazaar.Server.Souls" } ] }
```

An entry names a type and its assembly. `member` names a static property, field or parameterless method that supplies the instance or a list of instances (a pane list such as `RyuseiFudaPanes.Modules`). `os` limits an entry to operating systems: the entry stays in the list everywhere, so the graph and migration order still see it, and it registers nothing off its system (`Applies`). `//` comments and trailing commas are allowed. `Bazaar.Distribution` reads the file and loads the entries (`DistributionLoader`); a head that must keep a reference to one of its modules passes the instance in, and the loader uses it for the entry of that exact type. Adding or dropping a module is an edit to the file and to the program's project references, never to a C# list. A listed assembly that cannot be loaded, or a type that does not exist, fails the start with a message that names the entry.

Enforced by `ModuleFactsTests`: every entry names a real class in its assembly's project, the program references every listed assembly and embeds the file, and every component the server host's project closure ships and every pane module in src is listed. The ones that ship but are not listed yet are in `distribution-coverage-baseline.txt`, which only shrinks.

## 3. Entry point and lifecycle

A component implements one interface:

```csharp
public interface IBazaarComponent
{
    ComponentManifest Manifest { get; }
    void AddServices(IServiceCollection services, IConfiguration configuration);
}
```

Lifecycle, in order, for every enabled component:

1. **Discover.** First-party components are listed explicitly in the host composition (no assembly scanning, which keeps Native AOT open, doc 03). Third-party components are found in the component folder (section 8).
2. **Validate the graph.** Unique ids, no unknown or cyclic dependencies, every `requires` satisfied by the kernel or a dependency, every `provides` unique per role. Failure stops startup with the failing ids named.
3. **Order.** Topological order by `dependsOn`, ties broken by `id` so the order is stable.
4. **Register.** Each component's `AddServices` runs in that order. A component may only resolve services from the kernel or from components it depends on.
5. **Migrate.** The migration runner applies each component's migrations in dependency order (section 5).
6. **Start.** Hosted services run. A component's `BackgroundService`s start through the normal host.
7. **Stop.** Reverse order.

Enablement comes from settings (`Bazaar:Components:<id>:Enabled`). A disabled component is not registered and its migrations are not applied, but its contracts are still validated so that a dependent that needs it fails at startup, not at first use. Core components cannot be disabled.

**Optional components (PROPOSED, 2026-11-22).** When no `Enabled` setting exists for a component, the host uses the manifest's `enabledByDefault` (default `true`). A component with `enabledByDefault: false` is optional: it is not registered, its migrations are not applied and its panes and commands do not appear until the operator (or, for a client module, the company's module list) switches it on. An explicit setting always wins over the manifest, in either direction. The manifest validator rejects `enabledByDefault: false` on a kernel component and on any component that a default-on component lists in `dependsOn` as a hard edge, because the host would otherwise fail to start with the defaults. The same field is read by the client module host (doc 41b, `ClientModuleHost.Load`) so that the Rubedo playground (doc 41d section 7) ships in the build but stays off until a company includes it. Built on the server: `ComponentManifest.EnabledByDefault`, the two validator rules in `ComponentGraph.Order`, and `BazaarComponentRegistration.IsEnabled(configuration, manifest)` (used by `AddBazaarComponents` and the module activation host). `MigrationRunner` takes an `isEnabled` function: the migrations of a component that is off are not applied (the host passes the same rule as registration), and history rows of a component that was on and is now off do not count as "ahead", so the startup gate still passes. Client side: `ModuleManifest.EnabledByDefault`, and `ClientModuleHost.Load(..., enabled)` skips an off module with the quiet code `optional-off`; an explicit entry wins in either direction. No head passes the `enabled` map yet (heads read the company's module list), and the playground is in no head's list.

**Default enablement of the neutral feature modules.** DECIDED (owner, 2026-12-06): watchdog and hardware-probe on by default; export-framework, narrative and sleep-wake off until enabled. The per-module defaults are DECIDED; the `enabledByDefault` field that carries them is PROPOSED (the table row above, and the optional-component rule in this section, which is still an open owner question). `watchdog` and `hardware-probe` ship `enabledByDefault: true`, so a default install composes them with their default-on Postgres providers (`watchdog-postgres`, `hardware-probe-postgres`). Neither hard-depends on another component; their platform and adapter parts (`hardware-probe-linux`, `-windows`, `-vulkan`, `-report-import`, `watchdog-http`) stay off by default and hard-depend on them, which the validator allows (a default-off component may depend on a default-on one). With no hardware provider enabled the probe finds nothing and says so; it never throws or stops the host. `export-framework`, `narrative` and `sleep-wake` stay off until the operator enables them.

**Owner-managed install set and uninstall (PROPOSED, 2026-11-30, owner acceptance pending).** Status: PROPOSED. Nothing here is DECIDED. It adds no new mechanism and cites the existing ones: Kodo's "disable module, keep data" response (doc 46 incident table), the doc 49 rollout (snapshot, preflight, apply, verify, automatic rollback), and the A/B slots (doc 46 section 6). It joins three that exist (the `Enabled` rule above, the module selection and company build of doc 37 section 4a, and the Kodo A/B runtime slots of doc 46 section 6).

- **Distribution is the shipped set, not the live set.** `distribution.json` lists what a build contains. Which of those components run is the `Enabled` setting, falling back to the manifest's `enabledByDefault`. A component that is not integral to base function ships with `enabledByDefault: false` and is off on a fresh install until the owner switches it on.
- **Owner management.** Only the owner changes the live set, from the TUI Modules menu or the web admin Modules section (docs 58 and 51), through `IAdminModuleSelection`. Each change is audited with the owner's `Principal` (section 4.2).
- **Where the choice is stored (owner, 2026-11-30).** A file beside the data directory, `installed-modules.json` (`{"revision":N,"modules":{"id":true|false}}`, only choices that differ from the manifest default). The host reads it into configuration as `Cdax:Modules:<id>:Enabled` before the service graph is built, so it works with the database down.
- **Uninstall keeps data (owner, 2026-11-30).** Uninstall sets the choice to `false`: the module is not registered, its migrations stop being applied, its panes and commands disappear, and its data stays. There is no purge in v1.
- **Applying a change: rebuild and swap, never a stop (owner, 2026-11-30).** A commit (a) is checked for dependents, (b) queues one rebuild job, the same job as doc 37 section 4a, (c) builds the new server with the new module config into the inactive Kodo runtime slot, (d) runs the doc 49 preflight and snapshot, (e) swaps the Kodo pointer to the new slot with the probation window and automatic rollback of doc 46 section 6, so the server switches to the new build without stopping, and (f) rebuilds the clients without the module and publishes them to the in-place client update feed. The flag alone changes nothing until the swap. No new update or rebuild mechanism is added.
- **Incident freeze (PROPOSED, 2026-11-30; doc 46 section 16.3 item 2, module installs are blocked).** While a Kodo incident is open the install service refuses every change through `IInstalledModulesGate` (built, `Bazaar.Server.InstalledModules.IncidentFreeze`). Stages 2 and 3 add a second place that must obey the same freeze: the rebuild job and the A/B apply path (`SlotApplier`). Before a build is staged into the inactive slot, and again before the pointer swap, that path must ask the registered freeze state and refuse with the code `kodo_incident_freeze` while any incident is open, leaving the active slot and its pointer exactly as they were. A build already staged when the incident opens is not promoted until the incident exits (the owner may still roll back). The path must consult the same listener set the incident module drives (`IKodoFreezeListener` in `Bazaar.Server.Kodo.Incidents.Abstractions`), not its own flag, so a freeze can never be lifted in one place and held in another. Nothing applies updates today, so nothing needs holding yet.
- **Dependents.** A hard dependent that is still on blocks the change until the owner switches it off too. Soft dependents are not blocked; they degrade (section 2.2).
- **Kernel.** A kernel component cannot be switched off (existing validator rule).
- **Build order.** Stage 1, the selection bridge to `Enabled`, is built. Stages 2 and 3 are the `module-rebuild` component (`Bazaar.ModuleRebuild`, optional, off by default): a runner that claims the rebuild job, refuses while the incident freeze holds, builds the server for the module set (port `IServerBuildProducer`), stages it into the inactive Kodo slot and swaps (port `IServerSlotApply`, over Kodo's `SlotApplier` and its `ISlotApplyGuard`), then rebuilds and publishes the clients (port `IClientRebuild`). The ports fail closed until configured. The signing key's custody is the setting `ModuleRebuild:Signer` (default `none`) and is the owner's choice; the apply port has a sentinel implementation (`Bazaar.ModuleRebuild.Kodo`, setting `ModuleRebuild:Apply:Mode=sentinel`; its stager asks the incident freeze gate before staging and before the swap): the host stages and signs the build into the inactive slot with Kodo's `SlotStager`, drops a `promote` command with the signed candidate pointer into the sentinel's command folder, and waits on the sentinel's status file; the sentinel verifies, swaps, runs probation and rolls back. There are two signers: a development one (`ModuleRebuild:Signer=dev`, key path and id as settings) and one over Identity's signing service (`ModuleRebuild:Signer=identity`, purpose `update`, ECDSA P-256, key id setting `ModuleRebuild:IdentityKeyId`, default `identity-update`; the private key never leaves the service, the matching public key must be in the sentinel's trusted keys under that id, and this signer never creates the key, so with no key or a refusing service nothing is staged). **Selection guards (PROPOSED).** A selection that is empty, or that is committed against a module catalogue that was never published, is refused on every commit path (the Postgres selection and the install-set service): it would write an install set with everything off, secrets included, and the host could not start. The install-set file is read from `Bazaar:InstalledModules:Path`, else `Bazaar:Ops:DataDirectory`, else `Bazaar:Host:BootRoot`, else the host's own folder (so a new runtime slot starts with the set the build put in it); an operator who runs a host without those settings shares one file with every host started from the same build folder, so dev and test hosts set `Bazaar:Ops:DataDirectory`. **Custody (owner choice, relayed 2026-12-02: option A).** Identity holds the update key and each signing needs the owner's approval. **Approval per rebuild (PROPOSED mechanics).** A rebuild makes several signatures (the runtime manifest, the slot pointer, and with the update feed on, each client archive), so a prompt per signature would be unusable. The runner therefore asks for one owner approval per rebuild, after the incident freeze check and before anything is built: tool `module_rebuild.sign`, bound to the selection revision and a digest of the sorted module set, filed through the same Tier 2 approval queue as the other signing approvals (doc 14, doc 15) and spent once. While the owner has not decided (and after a store fault) the job is put back in the queue with the summary "owner approval pending" and nothing is built, staged or published; the runner asks again on every pass, which finds the same approval, so the owner approves once and the rebuild then runs by itself (a failed job is never retried for the same selection revision, so failing it would make the approval useless). A denial or an expiry ends the job failed. The approval covers only the signatures made inside that one rebuild job. **Trusting the key (PROPOSED).** The sentinel's trusted keys file is the trust root and must stay under the operator's hand, not the server process's, so the server never writes it. Two steps: the server component writes the key's public half to the file named by `ModuleRebuild:PublicKeyExportPath` (`{keyId, algorithm, publicKey, fingerprint}`, public data only, written when the key exists and never creating one); then the operator runs `bazaar-sentinel add-trusted-key --file <trusted keys file> --key-id <id> --public-key-file <export> --expect-fingerprint <hex>` on the sentinel's side. The command refuses unless the SHA-256 of the key matches the fingerprint the operator typed (read from the owner's approval or the admin screen, not from the export file), only adds or replaces that one key id, keeps every other key, writes atomically, and never removes or creates a key. The build producer (`Bazaar.ModuleRebuild.Publish`, settings `ModuleRebuild:Build:ProjectPath`, `WorkRoot`, `Dotnet`, `Version`) runs `dotnet publish` of the server project into a work folder and adds `installed-modules.json` rendered for the selection, so the new slot starts with the owner's module set. **Trimming the distribution (PROPOSED, 2026-12-09, owner acceptance pending).** With the setting `ModuleRebuild:Build:TrimDistribution=true` (default false, so an uninstalled module is only off, as before) the producer also hands the publish a trimmed copy of the server's `distribution.json` (MSBuild property `BazaarDistributionFile`, which the host project embeds in place of the shipped file; `ModuleRebuild:Build:DistributionPath` names the source manifest, default `Composition/distribution.json` beside the server project). The trimmer (`ManifestDistributionTrimmer`, in `Bazaar.ModuleRebuild.Component`) loads the shipped manifest, keeps every kernel component and every entry whose component id is in the selection, drops the rest, and refuses the build when a kept component hard-depends on a dropped one. The new build then does not load an uninstalled module at all: no manifest entry, no routes, no hosted services, no migrations. The module's assemblies still sit in the build (they are project references; removing them is a later step) and its data stays. The new slot's probation and automatic rollback (doc 46 section 6) cover a trimmed build that fails to start. The client step (`Bazaar.ModuleRebuild.Clients`, settings `ModuleRebuild:Clients:SourceRoot`, `IdentitySourceDirectory`, `Targets` (`desktop`, `android`; desktop by default) and `MaxAttempts`) composes the plan from the selection with the company build module's composer, runs its pipeline for every target into the company's output folder, and fails the step when the set is incomplete. It needs the company build settings (`Bazaar:CompanyBuild`); without them it stays the unconfigured step. The complete client set is then published to the in-place client update feed by `PublishingClientRebuild` (doc 37 section 4e, DECIDED by the owner 2026-12-09); an incomplete set or a failed build publishes nothing and the previous feed stays.

### 2.3a Service role entries (PROPOSED)

A client distribution entry may carry `"role": "service"`: a module with no pane that implements `IClientServiceModule` (docs/design/56-offline-sync-module.md section 9). `DistributionLoader.Load` skips every entry that has a role, so pane lists are unchanged; `DistributionLoader.LoadRole<T>(manifest, "service")` loads the service entries. Heads start them with `ClientServiceComposition`.

### 3.1 Host bootstrap port (PROPOSED, 2026-11-30, coordinator proposal, owner acceptance pending)

Status: PROPOSED. Nothing here is DECIDED, and no DECIDED text above is changed. It closes re-audit finding A-04: the host entry point and host composition name `Bazaar.InstalledModules` directly, only because the owner's install set has to be read into configuration before the service provider exists, and the shipped manifest list has to be handed to the install service. That is feature knowledge in the host (CLAUDE.md: `Bazaar.Server.Host` must not gain feature code; section 2.3: adding a module is a project reference plus a json edit, never C#).

- **The port.** `IHostBootstrap`, a one-method interface in a neutral abstractions project (`Bazaar.Host.Bootstrap.Abstractions`, no feature types). `void Bootstrap(HostBootstrapContext context)`. The context carries only: the host's configuration (`ConfigurationManager`, so a bootstrap can add a configuration source), the service collection, and the manifest list (`IReadOnlyList<ComponentManifest>`) of every component in `distribution.json`.
- **Who implements it.** A component class implements it next to `ICdaxModule`. `InstalledModulesComponent` implements it: it adds the owner's install set (`installed-modules.json`) as `Cdax:Modules:<id>:Enabled` configuration and registers the shipped manifests it needs. The host finds implementers through the distribution list it already loads (`HostComponents.All.OfType<IHostBootstrap>()`), so it names no feature type and names no feature type in C# (the project reference stays, as for every shipped module).
- **When it runs.** Once, in distribution order, after the configuration builder exists and before `AddCdaxModules` evaluates `Enabled` and before the service provider is built. It runs for every listed implementer whatever that component's own `Enabled` value, because the install set is what decides `Enabled` (a component that is off still contributes its file, so the owner can switch things back on). Its services follow the normal `Enabled` rule. A bootstrap never needs the database: it works with the database down, as the install set already does.
- **Failure.** A bootstrap that throws must not stop the host. The host catches it, logs a short code (never exception text) and starts with manifest defaults; the contributing component reports the problem through its module health (section 4.3, degrade, do not fail). This also covers a corrupt `installed-modules.json` (re-audit A-16).
- **What it does not do.** It does not add a hook to `Cdax.Core` or `Cdax.Core.Hosting` (they gain nothing; the port lives in Bazaar), it is not a plugin lifecycle, it does not run after the service provider exists, and it never reads or writes secrets.
- **Build order.** Port and `InstalledModulesComponent` implementation first; then the host calls the port and drops its direct `Bazaar.InstalledModules` references from `Program.cs` and `HostApplicationExtensions.cs`.

### 3.2 Module route contribution (PROPOSED, 2026-12-07, weekly audit M4, owner acceptance pending)

Status: PROPOSED. Nothing here is DECIDED, and no DECIDED text above is changed. It closes weekly-audit finding M4: `Bazaar.Server.Host/Program.cs` hand-lists about 70 module route maps, and only the Git and Company routes disappear when their module is switched off. Modules are optional and uninstallable (DECIDED), so a disabled module's routes must disappear too, and the host must not name feature route types (section 3.1, doc 04 rule 1).

- **The port.** `IModuleEndpoints`, a one-method interface in a neutral abstractions project (`Bazaar.Host.Endpoints.Abstractions`, no feature types): `void MapEndpoints(IEndpointRouteBuilder routes)`. A module (or its HTTP adapter component) implements it in its own project and registers it from its own `AddServices` (`services.AddSingleton<IModuleEndpoints, TheModuleEndpoints>()`).
- **Enablement is registration.** A component that is off never runs `AddServices` (section 3), so its `IModuleEndpoints` is never registered and its routes answer 404. The host holds no `IsEnabled` call for routes. An HTTP adapter that depends on a base module registers its own contribution, so the adapter is the one switch (its `DependsOn` already makes the base module a hard edge).
- **The host loop.** After `Build()` and the two middleware calls, the host maps every registered `IModuleEndpoints` in registration order (`app.MapBazaarModuleEndpoints()`). It names no feature type.
- **The auth guard.** The host does not pass a guard in. The module calls `HttpCallerGuard` (`Bazaar.Server.Http.Auth.Abstractions`), which fails closed through the registered `IHttpCallerAuthenticator` (503 when none is registered). A module with its own access check (Kodo, Analytics) keeps it and takes its authentication from the same guard.
- **What stays in the host.** Only platform routes: status, the web admin page, the update feed, sign-in and its WebAuthn registration, `whoami` and sign-out, the wire transports and wire discovery, and the setup endpoint. Each is listed by name in the architecture test; adding a name needs a docs change.
- **Enforced.** A test fails when `Program.cs` calls a `Map*` method that is not on the platform list (baseline to zero), and a test per sample module proves a disabled module answers 404 for its routes.

### 3.3 Host subcommand contribution (PROPOSED, 2026-12-09, weekly audit M5, owner acceptance pending)

Status: PROPOSED. Nothing here is DECIDED, and no DECIDED text above is changed. It closes the M5 leftover `Startup/MemoryGraphSubcommand.cs` (and its siblings): operator commands such as `memory-graph doc-ids` and `kek rewrap` hold feature logic, but the host has no port to hand them to, so they sit in `Bazaar.Server.Host` (section 3.1, doc 04 rule 1, CLAUDE.md: the host holds no feature code).

- **The port.** `IHostSubcommand` in a neutral abstractions project (`Bazaar.Host.Subcommands.Abstractions`, no feature types): `string Name { get; }`, `string Summary { get; }` and `Task<int> RunAsync(HostSubcommandContext context, string[] args, CancellationToken ct)`. The context carries only the output `TextWriter`, the host configuration (`IConfiguration`, the same sources the service reads), the pre-module data source port of section 3.4 and `Components`, the read-only list of the components this host loaded (`IReadOnlyList<ICdaxModule>`, added 2026-12-14, M8). `Components` exists so a subcommand can ask the components that provide a role for what they register (the KEK provider registrations that `github-app`, `gitlab-token` and `kek rewrap` need to open the key) without a service provider. The return value is the process exit code (0 success, 1 refused or failed).
- **Who implements it.** A component implements it next to `ICdaxModule`, in its own project, and the host finds it through the distribution list it already loads (`HostComponents.All.OfType<IHostSubcommand>()`), like `IHostBootstrap` (section 3.1). The host names no feature type.
- **When it runs.** Before the service provider exists, so a subcommand builds what it needs itself from the context. The host matches `args[0]` to `Name` (case-insensitive) and calls `RunAsync` with the rest of the arguments. It never starts the service for a subcommand. An unknown first argument is not a subcommand, and the host starts normally.
- **Enablement.** A subcommand of a component that is switched off in the install set is not offered: the host answers with one line that says `module not installed` and names the component, exit code 1, and never throws. Kernel subcommands (`migrate`, `db`, `volume`, `storage`) stay in the host until a later change moves them; this section moves only feature subcommands.
- **Which commands are kernel (2026-12-14, M8).** Kernel: `migrate`, `db`, `volume`, `storage` (and `storage seal-backfill` / `storage init`, which are sub-verbs of `storage`). They run before any module can load and manage the database, the data volume and the key custody boot root. Every other operator command is a feature command and is contributed by a component: `kek rewrap` and the secret-store imports `github-app import` and `gitlab-token import` (Identity side) and `enrol-code` (device enrolment). The kernel list is written down in `tests/Bazaar.Architecture.Tests/host-kernel-subcommands.txt`; adding a name to it needs a docs change here.
- **Failure.** A subcommand that throws is caught by the host, which prints one line with the subcommand name and exit code 1. It never prints exception text that could carry a connection string.
- **What it does not do.** It adds no hook to `Cdax.Core`, it is not an interactive shell, and it does not give a subcommand the service provider.
- **Enforced.** A test fails when `Program.cs` names a subcommand class from a feature namespace, and a sample subcommand test proves dispatch, the unknown-name path and the switched-off path. Since 2026-12-14 the host feature-code guard also counts static classes in `Startup/` (a static operator command is feature code like any other) unless the file is on the written allow-list with a reason, and `Program.cs` may dispatch only the names in `host-kernel-subcommands.txt`.

### 3.4 Pre-module data source port (PROPOSED, 2026-12-09, weekly audit M5, owner acceptance pending)

Status: PROPOSED. Nothing here is DECIDED, and no DECIDED text above is changed. It is the part of doc 04's migration wave 3 and 4 that the host start-up steps need: doc 03 steps 3 and 4 (instance lock, schema check) and the operator subcommands run before any module loads, so they cannot take `IDatabase` from DI, and today they name `Npgsql` directly (`DatabaseConnection`, `InstanceLock`, `KekSubcommand`, the audit component, the shared `NpgsqlDataSource` registration; doc 04 rule 1 forbids `Npgsql` in `Bazaar.Server.Host`).

- **The port.** `IHostDatabaseProvider` in a neutral abstractions project (`Bazaar.Host.Database.Abstractions`, no provider package): `ValueTask<DbDataSource> OpenDataSourceAsync(string connectionString, CancellationToken ct)` (builds the pooled source without connecting) and `IInstanceLock CreateInstanceLock(DbDataSource dataSource, InstanceLockOptions options)`. `IInstanceLock` and its status enum move into the same project. Both use the ADO.NET base types of doc 04 (`DbDataSource`), never a provider type.
- **Who implements it.** The database provider module. For Postgres that is a component in a Postgres project (`Bazaar.Host.Database.Postgres`) that owns the `Npgsql` reference, the advisory-lock instance lock and its watchdog. The host finds it through the distribution list (`HostComponents.All.OfType<IHostDatabaseProvider>()`); with none present the host reports "no database provider" through the status port and refuses to start in the same way it refuses an unreachable database (doc 04 rule 4).
- **Shared data source.** The host's `DatabaseConnection` keeps resolving the secret reference once, but builds the source through the port and holds it as `DbDataSource`. The provider component also registers `NpgsqlDataSource` (an alias of that same instance) for the `*.Postgres` store projects, which may name `Npgsql` (doc 04 rule 1). The host registers no provider type.
- **Subcommands that need the database** (`memory-graph`, `kek rewrap`) receive the port through `HostSubcommandContext` (section 3.3) and go through it; their SQL stays in their own `*.Postgres` project.
- **The audit component** is a module, not host code: it moves to the audit module's project and takes the data source from the provider component.
- **Failure.** A provider that cannot open a source throws the existing start-up refusal types (exit code and one log line as today). No behaviour change otherwise.
- **Enforced.** `host-npgsql-baseline.txt` goes to zero (doc 04 rule 1, architecture test), and a contract test per provider proves the instance lock is exclusive and released on dispose.

### 3.5 The core project holds no code (PROPOSED, 2026-12-09, weekly audit M5, owner acceptance pending)

Status: PROPOSED. Nothing here is DECIDED, and no DECIDED text above is changed. It closes the last M5 leaks in `Bazaar.Server` (core): doc 85 and DECISIONS-LOG round 39 say the core references only Abstractions, `Bazaar.Contracts` and `Cdax.Core`, and CLAUDE.md says `Bazaar.Server` must not gain feature code.

- **Provider reference.** `Bazaar.Server` drops its reference to `Bazaar.Server.Providers`. It uses no type from it. A project that needs the provider implementations references them itself.
- **Host options.** `BazaarHostOptions`, its validator, its start log and `AddBazaarHostOptions` are host-bootstrap facts (the database secret reference, the data root, the status listener), not core. They move to a neutral project `Bazaar.Host.Options` that references no feature and no provider. The namespace stays `Bazaar.Server.Hosting` and the public names stay, so the move costs no source changes. `Bazaar.Server` keeps a project reference to it so that consumers which reach it through `Bazaar.Server` keep building.
- **AssemblyMarker.** The placeholder type in `Bazaar.Server` is deleted; nothing references it.
- **The umbrella goes (owner go-ahead, 2026-12-09).** After the moves above `Bazaar.Server` is a project with no source file that only forwards references. Each project that reached an Abstractions project through it references that project directly, and `Bazaar.Server` is deleted. A project's references then show what it really uses.
- **Enforced.** `core-reference-baseline.txt` goes to zero, and an architecture test fails when a `src/Bazaar.Server` project exists or when any project references `Bazaar.Server`.

## 4. Contracts and dependencies

- A component references another component only through its contract assembly (`<Name>.Abstractions`) or through `Bazaar.Contracts`. A reference to another component's implementation project is a rule violation (section 6).
- Cross-component calls go through interfaces resolved from DI. A component never constructs another component's concrete class.
- Wire messages (client and server) stay in `Bazaar.Contracts` with the JSON codec (doc 02). A component that adds a wire message adds its contract types there, namespaced by component.
- Providers and adapters are a `provides` role. A role has one selected implementation, chosen by settings with the existing `auto` or explicit rule (doc 03). Adapters are many: each registers under its wire family name (for example `openai_chat`) and the gateway looks them up by name.

### 4.1 One dependency graph for Deps and written modules (owner, 2026-11-16, PLANNED)

Dependency modules (doc 42, tagged `Deps`) and written modules (first-party and third-party components) are one graph. Any node may depend on any other node, in either direction. There is no separate dependency manager and no one-way rule from modules to deps.

- **Hard edges** (`dependsOn`, and `requires` for kernel capabilities) mean the dependent cannot work without the target. Hard edges form a directed acyclic graph. The kernel checks this at install and at start, and names the cycle's ids when it fails. Hard edges set start order.
- **Soft edges** (`softDependsOn`) mean a feature works better with the target. Soft edges may form cycles, for example A and B each softly depend on each other while both hard-depend on C. Soft edges never set start order. A missing or disabled soft target degrades only the features that name it. The rest of the module still runs.
- Resolution happens from metadata before anything loads. The kernel reads all manifests, validates the hard graph, then computes start order from hard edges alone. Soft edges are wired after start, from the readiness of each target.
- Kodo readiness gates (doc 46 §10) follow hard edges. A failed hard target opens the readiness gate of every node that hard-depends on it. Soft targets raise an amber state, not a red one.
- Built: `ComponentGraph.Order` (start order from hard edges, cycles refused) and `ComponentGraph.Impact` (for one failed node, the transitive hard dependents to block and the soft dependents to mark amber). Not built: the `dependency` kind (doc 42 Q8 is open), `requires`, version ranges, and wiring `Impact` to the Kodo gates.

### 4.1a Mutual hard dependencies (PROPOSED, 2026-11-30, owner acceptance pending)

Status: PROPOSED. Written by a thread on the owner's module principle of 2026-11-30 ("modules can depend on each other both ways; the dependency graphs can be as tangled as needed; every module still works to the extent it can without its dependencies"). Nothing here is DECIDED. If the owner accepts it, it supersedes the sentence "Hard edges form a directed acyclic graph" in section 4.1 and the matching lines in doc 40 section 6.2 and doc 42; those lines are left as they are until then.

- Hard edges may form cycles. A cycle is a strongly connected component of the hard graph (two or more modules that reach each other). A module that lists itself in `dependsOn` is still a malformed manifest, not a cycle.
- Registration is order-free. The host registers the services of every enabled module before any module starts, so no module needs another to be started first in order to register.
- Start order comes from the condensation of the hard graph: acyclic parts start in dependency order as before, ties broken by id, so the order is the same on every start. A cycle is one start group. Its members start together, each with a bounded timeout (`ContainmentPolicy.CycleStartTimeout`), and a member can wait for a peer with `ModuleSupervisor.WhenReadyAsync`.
- A cycle member that throws or never becomes ready is failed (and restarted by the normal policy). The other members of the cycle keep running as `Degraded`: a hard edge between members of the same cycle degrades, it does not block. A hard edge from outside the cycle to a failed member still blocks.
- Kodo readiness gates (doc 46 section 10) follow hard edges as before, except that edges inside a cycle raise amber, not red.
- Tests: two- and three-member hard cycles start; a cycle with a failing member degrades the rest; order is identical across runs and input arrangements.

### 4.3 Degrade, do not fail (PROPOSED, owner principle 2026-11-30; pending owner approval)

Owner module principle: every module works to the extent it can without its dependencies. This section is the one pattern for it. It changes no DECIDED item. Hard edges keep their meaning (the kernel refuses to start a module whose hard target is missing; they may be mutual, section 4.1a), so the pattern is about what a module uses from another module **without** declaring a hard edge.

**Rule.** A module resolves a service type that another module owns in one of two ways only:

1. The owner is in `DependsOn`. Then `GetRequiredService` is allowed, because the kernel guarantees the owner is present. Declare a hard edge only when the module has nothing useful to do without the owner (a provider such as `constellation-postgres` for `constellation`).
2. Otherwise the owner is listed in `SoftDependsOn`, and the module uses the helpers in `Bazaar.Degradation.Abstractions`:
   - `services.TryAddSingletonOrUnavailable<T>(module, part, needs, create, unavailable)` builds the part when every type in `needs` is registered and a stand-in that answers "unavailable" (an empty result or `PartUnavailableException`) when not;
   - `services.TryAddSingletonOrNull<T>(...)` does the same where every consumer already treats `T` as optional (`GetService<T>() is null` means unavailable);
   - `sp.GetOptional<T>(module, part)` replaces `GetRequiredService<T>` for a one-off lookup and reports a gap;
   - `services.AddDegradationNeed(module, part, needs)` only declares a need, for health.

The check runs when the service is first resolved, not at registration, because soft edges set no start order.

**What a missing dependency does.** The module still registers, starts and stops. Hosted services, job handlers and wire handlers of an unavailable part are not built from the missing service: they are skipped or answer "unavailable". Nothing throws at start. A feature flag that the missing module owns reads as off.

**Host-composed harness ports (DECIDED, owner, 2026-12-06).** The coding harness start-up check follows this rule: when `Coding:Harness:Enabled` is true but a required port is unbound, the host starts with the harness disabled and a degraded `coding-harness` health entry naming the unbound ports (doc 17, start-up check).

**Reporting.** The optional `degradation` module (`Bazaar.Degradation`) adds one admin health check per declared need: healthy when every needed service is registered, degraded (never failing) when not, named `module:part` with the missing type names. Without that module the helpers still work; they only skip the report.

**Tests.** `ModuleAloneTests` composes each manifest with only its transitive hard dependencies, builds the provider, starts and stops every hosted service, and resolves every multi-registered service. `ModuleSubsetTests` removes one module at a time from the server distribution and repeats it. An architecture test (`ForeignRequiredServiceTests`, baseline empty) fails any `GetRequiredService<T>` for a type another module owns that is not a declared hard dependency.

### 4.2 Principal: who did it (owner, 2026-11-19)

Every record of who acted uses one type, `Principal`, defined in `Cdax.Core` (the standalone Core, with no package references) (it carries no feature): a `kind` and an `id`. Kinds are `agent`, `user`, `service` and `system`. Its canonical text form is `kind:id` (for example `user:dom`, `agent:charles`, `service:kek`, `system:setup`). Audit entries, setting changes, module and install decisions, secret scopes and callers, approvals and telemetry consent all carry a `Principal`, so a person's change is recorded the same way as an agent's. An agent-only field remains only where the thing really is per-agent (for example an agent's own model usage or Kanban assignee). The audit log keeps its single `actor` text column and its hash chain, now written as the canonical `kind:id`, so no migration is needed. Existing bare values (`kek`, `setup:plan`) are read as `service:` or `system:` by a one-time mapping.

## 5. Data ownership: migrations per component

- Each component owns a migration namespace: `src/<Component>/Data/Sql/<component-id>/NNNN_name.sql`. Numbers are local to the namespace.
- The migration history table is keyed by `(component_id, version)`. The runner applies namespaces in dependency order and records each file once.
- Components never write another component's tables. A cross-component read goes through the owner's contract. Foreign keys to another component's table are allowed only to a table the dependency declares in its contract.
- The existing shared `common/` namespace is frozen. New migrations go in their component's namespace. Applied `common/` files are **not moved**: history rows are keyed by `(namespace, version)`, so a moved file would look unapplied and re-run. Files such as `0001_core_schema.sql` also mix several components' tables, so they cannot be split without rewriting applied history. `MigrationNamespaceTests` in `tests/Bazaar.Architecture.Tests` enforces the freeze: no new file in `common/`, and no frozen file removed or renamed.
- Personal fields stay encrypted per person (doc 01 decisions in force), and a component that stores them uses the kernel's secret and crypto services.

## 6. Enforced boundaries

These are checked by the architecture tests in `tests/Bazaar.Architecture.Tests`, on every build. A seeded-violation test proves each rule fires (the pattern already used there).

1. A component's implementation project references only: `Bazaar.Contracts`, `Bazaar.Sdk`, the kernel contract project, its own abstractions project, and the abstractions projects of components it depends on. Anything else is a failure.
2. No component implementation references another component implementation. (Baseline: existing violations are listed in a file with an owner and a wave, and the list may only shrink.)
3. Platform-neutral components use no Windows-only API (existing rule).
4. A component's SQL lives under its own namespace folder. A check fails on a new file in `common/`.
5. Every component has a manifest and a registration test that resolves its services in a test host.
6. Client components reference `Bazaar.Client.Core` contracts only, never another head (existing rule).
7. (PROPOSED) A project that looks up another module's service names that module's component in `DependsOn` or `SoftDependsOn` (section 2.2).
8. (PROPOSED) A program lists the modules it ships in its distribution manifest, not in C# (section 2.3).
9. (PROPOSED, weekly audit M5) The host guard for feature code (`HostFeatureCodeTests`) does not trust a folder name. A file under `Composition/` or `Startup/` is composition only if it holds wiring: static extension classes on `IServiceCollection`, `IHostBuilder`/`WebApplication(Builder)` or `IConfiguration`, option records for them, and startup subcommands that call a module through its port. A type that holds feature logic, a SQL string or `Npgsql`, or an `HttpClient` belongs in its module project (`<Feature>`, `<Feature>.Abstractions`, `<Feature>.Postgres`) and is a failure in the host whatever its folder. A host file that stays because it is real composition and still names a feature needs a written reason in the baseline line.

Rule 2 starts with a baseline. The `common` folder and the flat `Server` project are the baseline's main debt, and wave 2 removes them.

## 7. Isolation: in-process by default, out-of-process when needed

- **In-process** (default, first-party): a component runs in the host process, shares the DI container, and is trusted to the level of its manifest.
- **Out-of-process** (`process: out-of-process`): the component runs as its own process and talks through the wire protocol (doc 02) or the engine adapter protocol (doc 20). The kernel starts and supervises it, applies its `requires`, and routes its contract calls over the connection. Use this for: the FreeLLMAPI sidecar (a separate proxy process, already how it is run), Postgres management (a managed child process, doc 03 role), engine bridges (Godot, Studio), and any third-party component that is not trusted.
- A component's contract is the same in both modes. The kernel provides an out-of-process proxy that implements the same interface, so callers do not change.

## 8. Third-party components and the loader

Third-party extension is wanted (owner, 2026-10-30), so the design allows it, but the first release loads only first-party components.

- A third-party component is a folder under the install's `components/` directory with `bazaar-component.json` (the manifest) and its assemblies.
- The loader reads the manifest first, then loads the assemblies in a collectible `AssemblyLoadContext` only after validation passes.
- A third-party component is **out-of-process by default**. In-process third-party loading requires a signed package and an owner approval recorded in the audit log (signing is OPEN; doc 20 Q7).
- It may reach only the contracts it declares in `requires`. Its SQL runs in its own migration namespace.
- Client panes from third parties load in the client through the same `AssemblyLoadContext` mechanism described in doc 20, only after signing. The server never loads client UI code.

AOT and trimming: first-party components are compiled in and stay AOT-friendly. The loader is a separate, opt-in path, so it does not constrain the core.

## 9. What is the kernel

The kernel is the only code the host hard-codes. It contains:

- Component discovery, graph validation, ordering, lifecycle and the enable/disable setting.
- Configuration binding (`Bazaar:` sections), options validation and the safe-defaults rule.
- The shared `NpgsqlDataSource`, the instance lock, the schema gate and the migration runner.
- The wire transport and codec (`IWireCodec`), and the status listener's bind and host wiring. The status endpoints, their options and the readiness port are the `status-http` component (`Bazaar.Server.Status.Http`, `Bazaar.Server.Status.Abstractions`).
- Secrets resolution and the taint/approval policy, because every component depends on them (doc 15).
- The Windows service and systemd hooks.

Everything else is a component, including GC log, Kanban, Vault, agents, gateway and its providers and adapters, settings UI, memory, Constellation and client panes. A new capability never adds a line to the host composition except its component's registration.

## 10. Migration plan in waves

Wave 0 (this PR): the model, the abstractions and graph validation in `Bazaar.Server`, the first converted component (Kanban), and rule 5 for it. Existing code keeps working; nothing else moves.

Wave 1: kernel split. Move discovery, ordering and lifecycle into a `Bazaar.Server.Kernel` folder; put the host composition's `Add*` calls behind component entries. Convert the gateway: `freellmapi` becomes a provider component, `openai_chat`, `anthropic_messages` and `gemini_generate_content` become adapter components. Convert settings and audit. Each conversion is one PR with its tests, and the wire contract stays unchanged.

Wave 2: data split, as decided 2026-11-02. The `common/` files applied before the freeze stay where they are and are frozen (section 5). Each component's new SQL goes in its own namespace. Components whose tables sit in `common/` keep those tables under the shared history until a later wave can rewrite them safely. GC log and Vault are components with their namespaces ready; Interrupts, Calendar, WorkLife, Council, Skimmer, Org and Souls become components as they are built, each with its contracts project.

Wave 3: project split. Each component's implementation moves to its own project (`Bazaar.Server.Components.<Name>` plus `.Abstractions`). Enforce rule 1 and 2 with no baseline left. Add the out-of-process proxy and move the FreeLLMAPI sidecar and managed Postgres onto it.

Wave 4: client seam. Doc 20 pane descriptors and the generic renderer in `Bazaar.Client.Core`. Dashboard, GC, Kanban and agent screens become `client-pane` components. Windows, Linux and Terminal heads register first-party panes.

Wave 5: third-party loader, signing, and the owner approval path (section 8). Opened only after waves 1 to 4 pass their gates.

Each wave gates on: green build and tests, architecture rules passing with the baseline no bigger than before, and a start test that brings the whole host up with every first-party component enabled.

## 11. New work today

Until wave 1 lands, new work follows the rule the coordinator relays to running threads:

- Give the work its own project or folder under `src/`, with one public `AddBazaarX()` registration called only from the host composition.
- Put its migrations in its own namespace (`components/<name>/NNNN_name.sql`), never in `common/`.
- Reference other components only through their contracts.
- Use the term "Bazaar Component" in docs and code. Mark any registration that wave 1 must convert with `TODO(component)`.

## 12. Open questions

1. Owner: confirm that every base function, including Kanban, GC and gateway, is a first-party component in v1, and that third-party loading is wave 5 (after signing and approval).
2. Owner: component enable/disable is a setting. Which components an operator may disable is a policy question (for example, may the taint policy be disabled?). Default: core components cannot be disabled.
3. Schema: the `(component_id, version)` history and the namespace folder layout need one answer before wave 2. Default: as in section 5.
4. Owner: confirm the optional-component rule above (`enabledByDefault`, explicit setting wins). Proposed because the Rubedo playground and other opt-in modules need a manifest-level default, and without one each module invents its own flag.
5. Doc 03 needs a `DataStore` provider role for managed Postgres (see MODULARITY-AUDIT section 5). It is a component under this model.

## 13. Standalone Core readiness audit (PROPOSED, 2026-11-19)

Coordinator request: get `Cdax.Core` ready to become the standalone CDAX Core System repo, dependency-free and product-neutral. This is the audit of `src/Cdax.Core` at main d7874f05. Nothing here is DECIDED; the two owner questions at the end block the code.

**What Core holds (9 files, about 210 lines).** `ComponentManifest`, `ComponentKind`, `ComponentGraph`, `ComponentGraphException`, `IBazaarComponent` and `BazaarComponentRegistration`. It has no reference to `Bazaar.Server`, `Bazaar.Contracts` or any other Bazaar project, and no `AgentId`, company, tenant or Postgres concept.

**Findings.**

| # | Finding | Where | Effect on standalone use |
|---|---|---|---|
| 1 | Two package references: `Microsoft.Extensions.Configuration` and `Microsoft.Extensions.DependencyInjection` | `Cdax.Core.csproj`; `IBazaarComponent.AddServices(IServiceCollection, IConfiguration)`; `BazaarComponentRegistration` | Core is not dependency-free. The manifest, kind and graph are pure; only the entry point and registration use the two packages. |
| 2 | Product names in public API: `IBazaarComponent`, `BazaarComponentRegistration.AddBazaarComponents`, namespace `Cdax.Core`, assembly `Cdax.Core` | 5 files in Core; `IBazaarComponent` is used in 32 files, `AddBazaarComponents` in 23, `ComponentManifest` in 41 | Not product-neutral. |
| 3 | Product-specific configuration key `Bazaar:Components:<id>:Enabled` | `BazaarComponentRegistration.IsEnabled`; 14 files reference the key | Hard-coded prefix. |
| 4 | A Bazaar rename recorded in generic code: `LegacyIds = { ryusei -> ryusei-schedule }` | `BazaarComponentRegistration` | History of one product's component ids inside the generic kernel. |
| 5 | Doc comments cite `docs/design/BAZAAR-COMPONENTS.md` and Bazaar terms (migration namespace, `gateway:adapter:openai_chat`) | all Core files | Cosmetic. |
| 6 | `ComponentManifest.MigrationNamespace` encodes the Bazaar SQL-per-component layout | `ComponentManifest` | Mild: a Postgres-migration convention in the kernel, but it is only a pure string mapping. |

**Proposed split (needs the owner's go-ahead).**

1. `Core` keeps only the pure parts: `ComponentManifest`, `ComponentKind`, `ComponentGraph`, `ComponentGraphException`. No package references. (A separate neutral component interface proved unnecessary: the graph works on manifests alone.)
2. The DI and configuration entry point (`AddServices(IServiceCollection, IConfiguration)`, `AddBazaarComponents`, `IsEnabled`, the configuration key and `LegacyIds`) moves to its own adapter module, for example `Cdax.Core.Hosting`, which keeps the two Microsoft packages. Heads and `Bazaar.Server.Host` reference the adapter. The namespace stays `Cdax.Core` in both projects until the owner names the standalone repo, so the split costs no source changes and a later rename is one mechanical pass. Done in the split PR stacked on this one; modules that only read manifests reference `Cdax.Core` alone.
3. The architecture tests gain a rule that `Cdax.Core` has no package or project references, so it stays dependency-free once split.

**Owner questions.**

1. **Names.** What are the standalone repo's namespace and public type names? The docs record "CDAX" only as a trademark and the pilot company (`Bazaar.CDAX`), and nowhere as the name of a Core System repo. Renaming `IBazaarComponent` and `Cdax.Core` touches about 40 files and every component's registration, and the `Bazaar:Components` key is an operator-facing setting that needs a compatibility read of the old key.
2. **Scope of the split.** Is the DI and configuration adapter module (item 2 above) the intended shape, or should Core keep `IServiceCollection` and accept the one package?

Coordination: the "Converge Bazaar and Resibo shared features" thread is adding `Principal` and `Scope` to Core and deleting `ProviderSelector` (#919). This audit touches none of those files; any change there lands through that thread.
