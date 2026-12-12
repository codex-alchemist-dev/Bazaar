# 85. Extraction portability: extracted libraries must work in any .NET project

Status: PROPOSED. Design intent only; nothing here is built. Owner clarification (2026-11-19): the goal is that what is extracted from Bazaar (Cdax.Core, Rubedo, the testing kit, Constellation.Renderer, Kodo, Aludel, Ouroboros, Tabula, Annales, the telemetry pipeline, the settings registry) is usable in any .NET project, not shaped for one consumer. Bazaar is one consumer among many. This document lists the portability rules, the extension points and the per-library readiness checklist. Every row is Bazaar's own PROPOSED design.
Extraction status (2026-11-29): Ouroboros is extracted to `Module.Ouroboros` (repo `codex-alchemist-dev/Module.Ouroboros`, consumed here as the submodule `external/Module.Ouroboros`). It holds version, update-decision and verifier contracts with pure logic only. Feed fetchers and the pinned-certificate verifier stay in `Bazaar.Updates`, a provider project and not a portability candidate. Channel naming stays OPEN (doc 49 section 12).
Depends on: BAZAAR-COMPONENTS.md (module model, section 4.2 `Principal`), 40-core-feature-modules-audit.md, 42-deps-as-modules.md, 02-wire-protocol-and-sync.md, 90-wire-transports-and-codecs.md, 49-gap-decisions-operations.md (offline merge rules), 48-gap-decisions-security-identity.md (audit chain, KEK, amounts), 14-identity-service-and-passport.md, 46-kodo-health-module.md, 74 (hardware probe), 76 (export framework), 81-program-logs-audit-vocabulary-and-retention.md, 83 (client patterns), DECISIONS-LOG.md (rounds 13, 25, 26, 28), `/mnt/project-files/convergence/CONVERGENCE.md` (sections 0, 4, 4a and 7).
Used by: the extraction of the libraries named above; doc 84 (a consumer-side counterpart); any later doc that touches a contract named below.

## 1. Purpose and scope

An extracted library is only worth extracting if a stranger can add it to an unrelated .NET project and use it. Today the candidate libraries still carry Bazaar assumptions: a company of agents, `AgentId`, `bazaar.*` settings keys, one database, one tenant, a screen with a person in front of it. This document removes those assumptions before extraction and fixes the rules every extracted library must meet.

Resibo, a planned program built on CDAX Core, is one example consumer, and a useful stress test (tenants, devices, several databases, offline operation). It is not the driver: no row below exists only for it and none carries its vocabulary.

The test for every row: the change is a field, an optional contract or a setting in a Bazaar-owned place, it is useful to Bazaar on its own, and it uses no vocabulary of Bazaar or of any one consumer.

Out of scope, and not decided here: how any specific consumer is built (doc 84 covers one consumer-side feature set); any consumer's modules, screens, schemas, rules or work packages; provider code, which stays in Bazaar (convergence section 4a).

## 2. Decided inputs

- Owner, 2026-11-19: shared repos hold contracts and pure logic only, with no third-party dependencies (convergence section 4a). Providers are plain modules with no selector and no role setting (owner, PR #919). Superseded in part by round 39 of DECISIONS-LOG (owner, 2026-11-29): providers are separate provider modules, named `<Neutral>.Module.<Provider>` when they get their own repository, and live in Bazaar only until their neutral module is extracted.
- Owner cards, 2026-11-19: generic `Principal` (agent, user, service, system) and `Scope` (install, tenant, user) in `Cdax.Core`; Aludel has one `IKekProvider` contract and is multi-database; Tabula's contract carries retention window, operation vocabulary and a reason-tagged access-grant event type; the settings registry is in wave 1; Identity stays a Bazaar module for now.
- Owner, 2026-11-19: "modules are a thing"; an installer can use any payload, "just have the modules".
- Owner, 2026-11-19 (DECIDED; PR #872, doc 48 section 11, DECISIONS-LOG round 28): amounts are exact and of arbitrary precision, "make the disk the limit": `numeric` when the value fits, chunked rows in the same Postgres beyond that, no field encryption, a length guard at intake.
- Owner, 2026-11-19 (DECIDED; PR #927, doc 90): JSON over WebSocket stays; every other transport and codec is an optional module.
- Owner rule, 2026-11-19 (DECIDED direction): everything is stored in a proper database, never in spreadsheet workbooks; spreadsheets are export outputs only. This is a floor, not a setting (section 10).
- Owner rule, 2026-11-19 (DECIDED direction): exports will eventually need to meet regulator-specific formats where a consumer requires one (for example a national tax authority's). Format details are OPEN until specifications are in hand; section 9 provides only the slot.
- DECISIONS-LOG: Resource Economy (money budgets) is REJECTED. That concerns agent budgets only and says nothing about money arithmetic in a commerce module.
- CLAUDE.md: .NET 11; JSON via `IWireCodec`; AGPL root with a module exception; configurability rule (round 13); server does all compute with listed client exceptions.

## 3. Conventions

- `Cdax.*` is a shared library (contracts and pure logic, no third-party dependency). `Bazaar.<X>` is a Bazaar module. A provider is its own plain module registered through the module manifest; an operator enables the ones they want, and when several are enabled a feature asks each (the multi-active provider set, convergence A1).
- Column "Owner" is the doc or module that owns the contract. Column "Change now" is the smallest change to make while it is cheap; "none" means the contract already fits.
- Examples in the "Extension point" column (a device, a sub-unit) are patterns, never designs for one consumer.

## 3a. Portability rules (apply to every extracted library)

| Ref | Rule | Check |
|---|---|---|
| P-01 | Contracts contain no Bazaar or consumer names or assumptions: no `AgentId`, company, GC or project vocabulary. `Principal` and `Scope` are generic. | Testing-kit vocabulary scan over public types and XML docs (configurable forbidden-term list). |
| P-02 | Settings keys, option names, log categories, environment variables and file names are not `bazaar`-prefixed. A library uses its own prefix (`cdax.<lib>.*`); a host may map it. | Scan over registered keys and defaults. |
| P-03 | No third-party package dependencies in a shared library: .NET base library and other CDAX contracts only. `Microsoft.Extensions.*` abstractions are used only where they ship in the shared framework or need no extra package; otherwise they live in a separate adapter module. | Package-reference architecture rule; dependency list printed in CI. |
| P-04 | Standard .NET integration: each library exposes a thin `IServiceCollection` adapter (`AddCdax<Lib>(...)` in a separate `Cdax.<Lib>.DependencyInjection` module), configures through the options pattern, and logs through an `ILogger`-compatible shape (a small logging contract plus an adapter). The core library works without a container. | Sample consumer (P-06) builds with and without the adapter. |
| P-05 | Plain package and versioning rules: SemVer per library; own repository and CI; target the day-zero set for every dependency at the same time: current LTS, current stable and current beta (for .NET: .NET 10 LTS, .NET 11 stable, .NET 12 preview, advisory where no SDK exists yet), per the owner's day-zero rule (2026-11-29) and CLAUDE.md; no code paths for any other runtime line; public API changes tracked; contract breaks bump the major. | CI public-API check; version rule in repo template. |
| P-06 | A sample consumer lives in each library's tests and is neither Bazaar nor the example consumer above: a small, unrelated console or worker project that references only the published package surface. | The sample builds and its tests pass in the library's own CI without the Bazaar repo present. |
| P-07 | No host assumptions: no Bazaar server, database, wire protocol, group chat, agent or screen is required. Storage, transport, clock, identity and key providers are injected. | Library tests run with in-memory fakes only. |
| P-08 | Providers and their dependencies stay out; a consumer supplies its own through its own modules. | Dependency rule P-03. |

## 3b. Extraction readiness checklist (per library)

A library is ready to extract when every line is true. The checklist is copied into each library's extraction PR.

1. Public types and XML docs pass the P-01 vocabulary scan.
2. Settings keys and defaults pass P-02.
3. Package references pass P-03; dependency list reviewed.
4. `AddCdax<Lib>` adapter exists, uses options, and the core works without it (P-04).
5. Logging goes through the `ILogger`-compatible contract.
6. SemVer set, public-API baseline recorded, own CI green (P-05).
7. Sample consumer (P-06) builds and passes using only the package surface.
8. Tests need no database, network, clock or hardware beyond the injected fakes (P-07).
9. Providers named in convergence section 4a remain in Bazaar and are listed as such in the library readme.
10. Licence and header follow CLAUDE.md (AGPL root, module exception).
11. Portability audit findings for the library (section 3c) are closed or tracked as work packages.

Libraries covered: Cdax.Core, Rubedo, testing kit, Constellation.Renderer, Kodo, Aludel, Ouroboros, Tabula, Annales, telemetry pipeline, settings registry.

## 3c. Portability audit

A line-by-line audit of each library against P-01 to P-08 is being written at `/mnt/project-files/convergence/portability-audit.md`. Its findings become work packages in this document (section 13), one per finding group, each citing the audit entry. Until the audit lands, the rows below are the known changes.

## 3d. Portability (import and export) library: first extraction slice

Status: PROPOSED (owner confirmed the extraction, 2026-11-29: "extract all of these"). Target repo `codex-alchemist-dev/Module.Portability`; assembly and root namespace `Module.Portability`.

- **Extracted (contracts and pure logic, no Bazaar, GC, Vault, Kanban or third-party references):** `CanonicalJson`, `ArchiveGuard`, `ImportLimits`, `ImportSecretScanner`, `ImportSecretGate`, `ImportPipeline`, `ImportJobStore`, `ImportAudit`, `ImportStaging`, `ExportBundle`, `ExportFileSink`, `ExportFileStore`, `ExportedFileHasher`, `BundleSigner`, `PortabilityExportOptions`, `Contracts`, `ExistingObjects`, `Importers`, `Exporters`, and the neutral types `Argon2Parameters` and `ImportTargets` (`ImportTargetKind`, `ImportProvenance`, `ImportItem`).
- **Stays in Bazaar (providers and domain):** GC, Vault and Kanban targets and sources; `ImportCommitter`, `ImportTargetWriter` and `ImportWithdrawal*` (they name the GC and Vault stores); the Argon2id key derivation in `ExportBundleCipher` (third-party `Konscious`); `ExportBundleAssembler` and `BundleReadme` until their seams exist (cipher, readme text); the Milanote, Miro, Trello, Obsidian, Docx and chat-log mappings; and the audit exporters, which belong to Tabula (section 5).
- **Open before the rest moves:** `ExportBundleAssembler` needs an injected cipher and readme text (two seams); `ImportTargetKind` values (`GcMessage`, `VaultFile`, `KanbanTask`) and the importer ids `bazaar.import.*` / `bazaar.export.*` are persisted, so renaming them needs a data migration (P-01, P-02); `ImporterContract` depends on the commit path.
- **Tests:** the extracted slice builds and tests alone (`Module.Portability.Tests`, xUnit v3), with Release build, `dotnet format` whitespace and style clean. The Bazaar tests for these files stay in Bazaar until the consuming project references the repo.

## 3e. Setup and telemetry libraries: readiness checklists

Status: PROPOSED. Written 2026-11-30 from the design audit (module drift). It records what each library must hold and must not hold; it changes no DECIDED line.

### Module.Setup (`Cdax.Setup`, repo `codex-alchemist-dev/Module.Setup`, consumed as `external/Module.Setup`)

- **Holds (generic engine only):** the plan model and its canonical form and hash, the loader, the semantic validator, the template loader and validator, the verification-check contracts, the secret-reference rules, the change planner, the exit codes, and the host naming options (`SetupNamingOptions`: config file name, secret scheme, module prefix). Hosts add plan sections and template sections through extension points (`ISetupPlanExtension`, `ISetupTemplateExtension`) and extend the template deny-list; a plan or template that holds an extension nobody registered is an error, never ignored.
- **Stays in Bazaar (`Bazaar.Server.Setup.*`, as data and extensions):** the first group chat and default agent choices, the GC-log partition count, GC types, Kanban columns, Soul presets, calendar and quota presets, the FreeLLMAPI source catalogue entry, the built-in mail client back-end id, and the Bazaar module-name prefix.
- **Checklist (section 3b applied):**
  1. P-01 vocabulary scan over public types and XML docs: no `bazaar`, `agent`, `soul`, `kanban`, `gc`, `freellmapi` (an explicit, documented allow-list only).
  2. P-02: no `bazaar`-prefixed file name, scheme or key default; the host's `SetupNamingOptions` supplies them.
  3. P-03: no third-party package reference.
  4. A neutral sample extension (a made-up domain) lives in the tests and proves the extension points (P-06).
  5. Builds alone for `net10.0;net11.0`; Release build, tests and `dotnet format` clean; public API baseline recorded.
  6. The readme lists what stays in Bazaar (above) and how a host adds a section.

### Module.Telemetry (`Cdax.Telemetry`, repo `codex-alchemist-dev/Module.Telemetry`, consumed as `external/Module.Telemetry`)

- **Package ids (fix):** the assembly and namespace are `Cdax.Telemetry` and the contracts package is `Cdax.Telemetry.Abstractions`, so the implementation package id is `Cdax.Telemetry` too. The project folder and repo keep the name `Module.Telemetry`; the old package id `Module.Telemetry` is retired before the first publish. Rule for every extracted repo: repo `Module.<X>`, assembly, namespace and package id `Cdax.<X>[.Abstractions]`.
- **Holds:** capture, consent, fingerprinting, grouping and redaction contracts and pure logic.
- **Stays in Bazaar:** the Postgres store, the upload transport, the consent screens and every provider (`Bazaar.Diagnostics`).
- **Checklist (section 3b applied):** P-01 and P-02 scans clean (no Bazaar terms in public types, log categories or setting keys); no third-party packages; `AddCdaxTelemetry` adapter in a separate DI module (P-04); builds alone for `net10.0;net11.0` with in-memory fakes only (P-07); public API baseline recorded; readme lists what stays in Bazaar.

## 4. Cdax.Core: Principal, Scope, manifest, clock

| Ref | Extension point or contract | Owner | Change now |
|---|---|---|---|
| R-01 | A non-human actor such as a device or daemon is a `Principal` of kind service, never a user | `Cdax.Core`, BAZAAR-COMPONENTS 4.2 | Document the canonical text form `service:<device-id>`. No new kind. |
| R-02 | A record may be performed by one principal on behalf of another (a service acting for a signed-in person) | `Cdax.Core`; Tabula contract | Allow an optional `onBehalfOf` `Principal` beside `Principal`. Audit entries carry both. Useful to Bazaar for agents acting for a user. |
| R-03 | Scope has three kinds (install, tenant, user); a tenant may contain sub-units | `Cdax.Core` (owner card A2) | Document a sub-path inside a tenant scope (`path="<unit>/<id>"`) instead of adding a fourth kind. The three decided kinds stay. |
| R-04 | Module families can be grouped and kept independent | BAZAAR-COMPONENTS sections 2 to 4; doc 40 | Add a free-text manifest field `family` (grouping only, no behaviour). Add an architecture rule that a module never names another family's ids in `dependsOn`; the rule lives in the testing kit. |
| R-05 | Which copy of a data class is authoritative (install, tenant, sub-unit) | manifest, `Cdax.Core` | Add an optional manifest list `dataAuthority` that the sync engine and installer can read. Declarative only. |
| R-06 | Several provider modules of one kind enabled at once | `Cdax.Core` (convergence A1) | Make the multi-active provider set a first-class kind so a feature can ask every enabled provider what it supports. |
| R-07 | Clocks on remote machines may be wrong; records need ordering that survives it | `Cdax.Core` clock contract; doc 49 (HLC); testing-kit `FakeClock` | Records carry local time, hybrid logical clock and server arrival time. Drift beyond a limit raises a Kodo attention (doc 81). |

Added portability rows:

| Ref | Extension point or contract | Owner | Change now |
|---|---|---|---|
| R-47 | Settings keys and option names free of host prefixes | `Cdax.Settings`; P-02 | Libraries use `cdax.<lib>.*` keys; a host maps or aliases them. No `bazaar.*` key in a shared library. |
| R-48 | Standard DI and logging adapters | each `Cdax.<Lib>`; P-04 | Separate `Cdax.<Lib>.DependencyInjection` adapter module; options pattern; `ILogger`-compatible logging contract. |
| R-49 | Sample consumer per library | `Cdax.Testing`; P-06 | Template for a neutral sample project and CI job. |

### 4a. Per-module containment (`Cdax.Core.Hosting`)

Status: PROPOSED. Written 2026-11-29 to describe the shipped `ModuleSupervisor` (Cdax.Core PR #4 and its follow-up). Owner review is pending. Nothing here is a DECIDED Bazaar rule until the owner accepts it.

Scope: a managed exception thrown by a module's start, or by work run through `InvokeAsync`, is contained at the module boundary. Native crashes and out-of-process isolation are not covered here. Doc 84 R046 (worker process per loaded model) and the out-of-process mode in doc 84 section 8 remain the place for those.

| Ref | Extension point or contract | Owner | Change now |
|---|---|---|---|
| C-01 | A managed failure is data, not a throw across the boundary | `Cdax.Core.Hosting.ModuleSupervisor` | `InvokeAsync` returns `ContainedResult<T>` with a `ModuleFailure`. `OperationCanceledException` from the caller's own token is rethrown. |
| C-02 | Restart backoff | `ContainmentPolicy` | Delay before restart attempt `n` is `BaseDelay * 2^(n-1)`, capped at `MaxDelay`. `MaxRestarts` attempts per failure, then the module stays `Failed`. Restarts run on supervisor-owned background tasks; the failing call never waits. |
| C-03 | Flap cap across recoveries | `ContainmentPolicy.MaxRecoveries` (default 5) | Each successful recovery counts once. When the count reaches `MaxRecoveries`, the next failure is final: no restart is scheduled, the module stays `Failed`, and `RestartAbandoned` is raised. Zero means no automatic restart at all. The count is not reset by the host. |
| C-04 | Dependency marking | `ComponentGraph.Impact`, `ModuleSupervisor.ImpactOf`, `IsBlocked` | A failed module marks its soft dependants `Degraded`. Hard dependants are reported as blocked and refused by `InvokeAsync`. The supervisor does not change blocked modules' states. `StartAllAsync` lists a module that is blocked by a down hard dependency under `Blocked`, not `Started`, even when its state is still `Healthy`. |
| C-05 | Observers cannot break the boundary | `ModuleSupervisor.Changed` | An exception thrown by a `Changed` subscriber is contained. It is kept as `ObserverFault` and is never rethrown into the failing call or the restart task. |
| C-06 | Host decides teardown | host | The supervisor never stops a component itself. The host reads `ImpactOf` and decides. |
| C-07 | Mutual hard dependencies (PROPOSED, 2026-11-30, owner acceptance pending) | `ComponentGraph.Plan`, `ModuleSupervisor`, `ContainmentPolicy.CycleStartTimeout` | `ComponentGraph.Order` no longer refuses a hard cycle. `Plan` returns start groups (strongly connected components of the hard graph, ordered by dependency then id; members ordered by id). The supervisor starts the members of a cycle together, each bounded by `CycleStartTimeout` (default 30 seconds); `WhenReadyAsync(id)` lets a member wait for a peer. A member that throws or times out fails under C-02. Hard edges between members of one cycle degrade, not block, in `Impact`, `IsBlocked` and `StartAllAsync`; hard edges from outside the cycle still block as in C-04. See BAZAAR-COMPONENTS section 4.1a. |

Not covered: native crashes, process isolation, and any circuit breaker across hosts. C-03 is the only cross-recovery limit.

## 5. Settings registry, Aludel, Tabula, Annales

Status (2026-11-29): the settings registry is extracted to `codex-alchemist-dev/Module.Settings` (namespace `Cdax.Settings`). It holds the keys, registry, store and audit contracts and the in-memory audit sink. Bazaar keeps the Postgres store, the audit writer, the security floors and the built-in key sets, and consumes the module as the submodule `modules/Module.Settings`. R-08 and WP4 stay open for the module.

| Ref | Extension point or contract | Owner | Change now |
|---|---|---|---|
| R-08 | Settings resolved by scope with floors that no narrower scope may loosen | `Cdax.Settings` (convergence section 4; doc 03) | Resolve most-specific-wins across install, tenant, tenant sub-path, user, with the floor rule enforced in the resolver. Emit reload events. |
| R-09 | Tenant isolation without callers passing a tenant id | `Cdax.Aludel` contract; `Bazaar.Data` provider modules | Define `ITenantStore.Open(Scope)` returning a store bound to one tenant; no API accepts a tenant id on a query. Provider decides schema-per-tenant or database-per-tenant (operator setting). |
| R-10 | Several databases and engines behind one contract | `Cdax.Aludel` (convergence 4a; doc 04) | Keep the multi-database contract free of Postgres-only assumptions so a second engine can follow. |
| R-11 | Key purposes and per-tenant keys | `Cdax.Aludel`, `ISecretStore`, `IKekProvider` | Add a documented purpose enum (`TenantData`, `DeviceCredential`, `Signing`, `ChannelComms`); per-tenant data keys wrapped by the KEK, so deleting a tenant destroys its key (crypto-erase). |
| R-12 | Signing without exposing the key | `Cdax.Aludel`; doc 48 section 5 | Add an `ISigner` operation that signs inside Aludel and never returns key material. |
| R-13 | Hardware-backed keys (TPM, secure enclave, Android keystore) | `Bazaar.Aludel.<Provider>` modules | None to the contract; each is a provider module. Android keystore ties to doc 29. |
| R-14 | More than one tamper-evident chain, each independently verifiable | `Cdax.Tabula`; doc 48 sections 5.2 to 5.4 | Allow named chains (`ChainId`) instead of one global chain. |
| R-15 | Retention window per class and tenant, with a floor | `Cdax.Tabula` (owner card) | Retention is a per-tenant, per-class setting with a floor. No default is hard-coded in the shared library. |
| R-16 | Checkpoint anchoring outside the machine; verifier usable with no system access | `Cdax.Tabula` sinks; doc 48 section 5.4 | Anchor sinks are provider modules (`Bazaar.Tabula.Anchor.<Sink>`). Ship the verifier as a standalone executable with a documented export file format. |
| R-17 | Facts that must be retained are kept while personal fields are erased | doc 79 Account Guardian; doc 81 | Write the rule once: retained audit facts stay, personal fields are crypto-erased (R-11). |
| R-18 | Redaction of sensitive number patterns in logs, with a rule set a consumer extends | `Cdax.Annales`; doc 43 redactor; convergence A6 | Make redaction a pluggable rule set, add a mandatory, non-disableable pattern class, and a per-tenant log scope. |

## 6. Rubedo, Kodo, Ouroboros

| Ref | Extension point or contract | Owner | Change now |
|---|---|---|---|
| R-19 | Declarative views that target more than a screen | `Cdax.Rubedo` (doc 41c) | Add a `surface` field on a view (`screen`, `print`, `secondary-display`). Pure data, no new dependency. |
| R-20 | Degraded states in health | `Cdax.Kodo`; doc 46, doc 75 | Allow a probe to report degraded (for example a resource running low) distinct from failed. Add an aggregate score per scope sub-path for status pages (doc 77). |
| R-21 | Staged, health-gated updates that avoid busy periods | `Cdax.Ouroboros` (rings, release dirs); doc 46, doc 49 section 3 | Take an `IMaintenanceWindow` contract that any module may answer; default always open. |
| R-22 | A client that stays offline for days then meets a new release | `Cdax.Ouroboros`; doc 49 | State a version-skew policy: the server accepts a client at most N releases behind and says which contract versions it still speaks. |
| R-23 | Updates leave a record | doc 81; Tabula | Every update writes an audit entry with old and new version. |

## 7. Testing kit

| Ref | Extension point or contract | Owner | Change now |
|---|---|---|---|
| R-24 | Cross-family independence rule (R-04) | `Cdax.Testing`; doc 78 | Add the architecture rule. |
| R-25 | Forbidden-field scan over contracts and migrations | `Cdax.Testing` | Add a scan that fails on a configurable list of forbidden column and field names (used for the redaction floor in R-18). |
| R-26 | No spreadsheet as a store | `Cdax.Testing` | Add the architecture rule in section 10. |
| R-27 | Hardware-free testing of any provider contract | `Cdax.Testing`; doc 78 failure injection | Every provider contract that touches hardware ships a deterministic fake with a failure-injection mode. The kit gets a generic fake-provider harness; specific fakes are written when a contract exists. |
| R-28 | Export golden-file harness | `Cdax.Testing`; doc 76 | Provide a harness that runs a format module twice on the same input and compares bytes. Samples come only from operators, never from the public repo. |

## 8. Bazaar modules

| Ref | Extension point or contract | Owner | Change now |
|---|---|---|---|
| R-29 | Export formats are provider modules, one per format | doc 76 `Bazaar.Server.ExportFramework`; `Bazaar.Server.Export.<Format>` | Add `IReportFormat<TReport>` and a manifest data field `specReference` (document name, version, date obtained). Detail in section 9. |
| R-30 | Wire transports and codecs are optional modules | doc 90 (PR #927) | None. Any other consumer is an ordinary wire client; they use doc 90's published schema. Nothing is designed here. |
| R-31 | Offline queue and merge rules not tied to GCs | doc 49 section 4; doc 83; doc 02 replay | Extract `IOfflineQueue`, `IMergeRule<T>`, a device sequence and the hybrid logical clock into `Bazaar.Client.OfflineSync` (+ `.Abstractions`). Preserve doc 49's rules: append-only facts de-duplicate by client id; server-owned data is not offline-writable; field-level merge elsewhere. |
| R-32 | Replay-safe inbound callbacks | doc 82 idempotency; doc 15 taint | A generic `Bazaar.Server.Webhooks` module: signature verified before parse, event id stored for replay rejection, bodies treated as untrusted. Bazaar needs it for GitHub callbacks anyway. |
| R-33 | Audit with several actors and chains | doc 81 vocabulary; doc 48 | Vocabulary carries `onBehalfOf` (R-02) and `ChainId` (R-14). |
| R-34 | Money type | doc 48 section 11; PR #872 | See section 11. |
| R-35 | Auth methods beyond passkeys, as modules | `Bazaar.Server.Identity`; doc 14, doc 32 | Make an `AuthMethod` contract so a local short credential can be a module that unlocks an already-authenticated session on one device only. It never grants server sign-in; the authentication floor is unchanged. |
| R-36 | Roles as data with permission lists, scoped by `Scope` | `Bazaar.Server.Identity`; doc 72 Groups | Role assignments carry a `Scope` (R-03): the same person may hold a role in one sub-unit and not another. |
| R-37 | Second-person approval recorded in the entry | doc 15 approval tiers | Allow the approval card to record the approver's `Principal` in the same audit entry. |
| R-38 | Reason-tagged operator access to tenant data | doc 72 access grants; Tabula event type | None; reuse. Hosted operators read through grants and the tenant owner is notified. |
| R-39 | Attached devices as a source in the hardware probe, with leases | doc 74 (`DeviceKey`, resource ledger) | Reserve an external-device probe source and reuse the ledger's TTL-and-heartbeat lease for shared devices. No device or relay is designed here. |
| R-40 | LAN-only operation with the internet down | doc 03; doc 39 (Conduit) | Keep Conduit optional and add a `Bazaar.Conduit.Lan` module for LAN discovery. Useful to any home-server install. |
| R-41 | Installer takes any payload | doc 37; doc 42; doc 45 | `InstallPayload` is a data file (module ids, versions, settings), no code. `Bazaar.Installer` reads it, checks signatures, stages modules, runs the wizard; output formats are modules (`Bazaar.Installer.<Format>`). |
| R-42 | Notifications as a channel registry | doc 22; doc 94; convergence section 4 (candidate library) | Extract the channel-neutral contracts to `Module.Notifications` as doc 94 proposes (PROPOSED); providers are separate provider modules (round 39). A link to a blob is a signed, expiring URL. |
| R-43 | Per-tenant lifecycle hooks (create, suspend, export, delete) | doc 03, doc 32, doc 49 | Reserve lifecycle events in the module contract so modules can react. Delete follows crypto-erase (R-11). |
| R-44 | Onboarding step that shows what a chosen module set does and does not cover | doc 45; DECISIONS-LOG round 13 | Allow a wizard step to read a module's `coverage` and `notCovered` metadata and record an audited acknowledgment. |
| R-45 | One-way import from legacy files | doc 76 reimport; doc 44 | None; importer modules (`Bazaar.Server.Import.<Format>`) already fit. A spreadsheet is imported into the database, never written back. |
| R-46 | Content from outside is untrusted | doc 15 taint; doc 73 screening | None; webhook bodies and scanned or imported data enter as untrusted. |

## 9. Regulator-specific exports: the slot only

Direction is DECIDED, content is OPEN. No regulator specification is in hand, and this document invents no field list, layout, file name or submission rule.

- Doc 76's framework gets one provider module per format and a rule that a format module declares a `specReference` in its manifest data. A format module without one is marked `draft` and cannot be enabled where an operator's configuration requires a regulator-specified output.
- `IReportFormat<TReport>` takes sealed or journalled data in and produces a file out. A format module is a pure transformation: it reads and never writes, and a re-run on the same input is byte-identical (testable with R-28).
- Spreadsheet formats (xlsx, csv) carry `kind: review-copy` in their manifests. Where a regulator format exists, a spreadsheet is not the regulator-ready output.
- Every format module has a golden-file test set. Samples come only from the operator or accountant, never from the public repo (CLAUDE.md: no private material in git).
- Format module names are reserved by whoever writes them; no content is written from guesses.

## 10. Database-only storage (floor)

No module persists state in an Excel workbook, CSV or other flat spreadsheet file. This is a floor, not a setting.

- The database is whatever Aludel's multi-database contract provides; all access goes through that contract, so the rule holds for every engine.
- A spreadsheet may be imported one way into the database (docs 44 and 76) and exported as a review copy. An exported copy of sealed data carries a hash of its source.
- The testing kit enforces it (R-26): no spreadsheet library is referenced from a storage path, and no migration or repository writes a spreadsheet. Spreadsheet-writing code lives only in `Export.<Format>` and importer modules.
- The rule is recorded in the Aludel contract documentation.

## 11. Money

The arbitrary-precision decision exists (PR #872, doc 48 section 11, DECISIONS-LOG round 28). This document adds nothing to it and states only what must stay open:

- Amounts are exact; floating point is never used for money or quantity, and there is no implicit conversion to `double` or `decimal`. Storage is `numeric` when the value fits and chunked rows in the same Postgres beyond that; no second store, no clamping, no field encryption; every entry point (wire, HTTP, import, webhook, configuration) refuses text longer than the intake guard before scanning it.
- The numeric core must be reusable by any consumer without referencing agent-budget vocabulary (P-01). A `Currency` (ISO 4217 code and minor-unit exponent), rounding mode, allocation and exchange-rate value would be added when a module that needs them is designed; Bazaar adds none now. Whether the shared core lives in `Cdax.Money` or is copied from `Bazaar.Contracts/Numerics` is a module-boundary matter for doc 40; the rules hold either way.
- The REJECTED Resource Economy concerns agent budgets only; it does not forbid a money type in other modules.

## 12. Resolved points

| Ref | Point | Resolution |
|---|---|---|
| C-01 | "Do not add Protobuf tooling" versus gRPC modules | Resolved in doc 90: lifted for the gRPC and Protobuf codec modules only. Nothing further here. |
| C-02 | "Server does all compute" versus local hardware attached to a client | Not decided here. Any future local-device access is a client-side exception that needs its own owner decision at the time a device contract is designed; this document only reserves the probe source (R-39). |
| C-03 | Passwordless authentication versus a short local credential | A local credential only unlocks a session already authenticated by a passkey or device credential (R-35). Authentication floor unchanged. |

## 13. Work packages

None is built now. Each is its own PR with its test and states `Docs section this implements: 85, <section>`.

| WP | Content | Rows | Depends on |
|---|---|---|---|
| WP1 | This docs PR and the README index row | all | none |
| WP0 | Portability rules P-01 to P-08 as testing-kit scans and CI checks; sample-consumer template; R-47 to R-49 | P-01 to P-08, R-47 to R-49 | none |
| WP15 | Findings from `/mnt/project-files/convergence/portability-audit.md`, grouped per library (section 3c) | per audit | WP0 |
| WP2 | `Principal.onBehalfOf` and `Scope` sub-path contracts, serialisation tests | R-02, R-03 | none |
| WP3 | Manifest fields `family`, `dataAuthority`, `specReference`; multi-active provider set; architecture rule | R-04 to R-06, R-24 | WP2 |
| WP4 | Settings resolver with floors | R-08 | WP2 |
| WP5 | Tabula named chains, retention per class, anchor sinks, standalone verifier | R-14 to R-16 | WP2 |
| WP6 | Aludel purposes, per-tenant keys, `ISigner`, `ITenantStore` | R-09, R-11, R-12 | WP2 |
| WP7 | Rubedo `surface`; Kodo degraded state; Ouroboros window and skew | R-19 to R-22 | none |
| WP8 | Annales mandatory pattern; testing-kit rules and harnesses | R-18, R-24 to R-28 | none |
| WP9 | `Bazaar.Client.OfflineSync` extraction | R-31 | WP2 |
| WP10 | `Bazaar.Server.Webhooks` | R-32 | none |
| WP11 | `AuthMethod` contract | R-35 | none |
| WP12 | `Bazaar.Installer` and `InstallPayload` | R-41 | WP3 |
| WP13 | `Bazaar.Conduit.Lan` | R-40 | none |
| WP14 | `IReportFormat<TReport>` in doc 76's framework | R-29 | WP3 |

**Kodo extraction (WP15, 2026-11-29, owner request).** Kodo is extracted to `codex-alchemist-dev/Module.Kodo` (library `Kodo` with wire DTOs in `Kodo.Contracts`, `Kodo.Testing`, `Kodo.Tests`). It builds and tests alone on .NET 11. Its namespaces drop the `Bazaar` prefix; the remaining P-02 setting-key work is open. Doc 46 section 19 item 13 records the decision.

**Jobs extraction (2026-11-29, owner request).** The job queue moves to `codex-alchemist-dev/Module.Jobs`, namespace `Cdax.Jobs`, with projects `Module.Jobs.Abstractions`, `Module.Jobs`, `Module.Jobs.DependencyInjection` and `Module.Jobs.Postgres` (the store and its job-table migration). The poller depends on `IJobStore`; `PostgresJobStore` is the provider Bazaar registers in the host. Bazaar consumes the repository as a git submodule at `external/Module.Jobs`, pinned to a commit, because no package feed exists yet. Publishing packages is open.

**Record-bound claims versus job queues (coordinator proposal, 2026-11-30, PROPOSED, owner review pending).** Module.Jobs owns generic deferred work: a kind, a JSON payload, a lease and retry with backoff. `ITransactionalJobStore<TTransaction>` (Module.Jobs #4) lets a consumer enqueue in its own transaction. A claim over a domain table's own rows, where the row is itself the durable record and the claim is a status on it (`github_delivery`, `crash_action_outbox`, `module_rebuild`, `ryusei` triggers, the agent inbox in doc 06), is not a second job queue, and moving it onto Jobs would add a job row beside the domain row instead of removing one. Those stay as they are and are listed in `tests/Bazaar.Architecture.Tests/concept-owners-baseline.txt`. New background work that has no domain row of its own goes to Module.Jobs. A new hand-written `FOR UPDATE SKIP LOCKED` claim outside Jobs needs a line in that baseline with the reason.

**Identity extraction (2026-11-29, owner request).** The sign-in contracts and in-memory reference stores move to `codex-alchemist-dev/Module.Identity` (namespace `Cdax.Identity`, packages `Module.Identity.Abstractions` and `Module.Identity`). Bazaar mounts it as `external/Module.Identity`. Providers stay in Bazaar: the handoff redeemer, sign-in endpoints, WebAuthn, the Postgres stores and the ASP.NET helpers. Roles and groups move in a later wave, because they depend on approvals and biometric contracts. Cdax.Core is one copy: Module.Identity takes Bazaar's `src/Cdax.Core` when mounted here.

**Status extraction (2026-11-29, owner request).** The health and status vocabulary (health checks, the overall rollup, queue depths, the plain-text status view and the source ports) is extracted to `codex-alchemist-dev/Module.Status`. Its namespace is `Cdax.Status` (`Cdax.Status.Abstractions` for contracts, `Cdax.Status` for the rollup and text logic). It has no package references and builds and tests alone on .NET 11. Bazaar's providers stay in Bazaar for now as their own provider modules (round 39): the database facts reader, the agent, gateway and group-chat checks, the HTTP endpoints and the status TUI client. The stale-snapshot rule (doc 77 section 7.2) is not part of the library while doc 77 is PROPOSED. The Bazaar consumer change follows once the repository exists and the consumption mechanism is decided (see the Kodo precedent above).


**Rubedo extraction (WP17, 2026-11-29, owner request).** Rubedo is extracted to `codex-alchemist-dev/Module.Rubedo`: library `Cdax.Rubedo` (the lexer, parser, type checker, evaluator, formatter and view-document reader, from `src/Bazaar.Rubedo`) and `Cdax.Rubedo.Tests`. It builds and tests alone on .NET 11 with 117 passing tests and `dotnet format` clean. The `Bazaar.Rubedo.*` projects that host the analysis, docs tool, language server and client views stay in Bazaar and reference the library through a git submodule at `external/Module.Rubedo` (round 38 in DECISIONS-LOG). Known open items: the view split (R2) and the sample consumer (P-06).
**Backup extraction (WP16, 2026-11-29, owner request).** The backup library is extracted to `codex-alchemist-dev/Module.Backup`: backup contracts (`IBackupTarget`, `IBackupEngine`, run and set records), `RetentionPlanner`, the bundle manifest and layout checks, and `BackupSetDigest`. Namespace `Cdax.Backup`, not `Module.Backup`, because the `Module` namespace trips analyzer CA1716. The manifest format name is a parameter (default `backup-manifest`); Bazaar has no production manifest writers, so it passes no legacy name. Providers (`pg_basebackup`, restic, process runner, jobs, settings, recovery and Fido2, the restore wizard, the cookie-profile filter, the erasure-window policy) stay in Bazaar for now and become `Backup.Module.Restic`, `.PgBasebackup` and `.Directory` provider modules (round 39). The Bazaar consumer change follows in its own PR, through the `external/Module.Backup` submodule.

**Database and Postgres extraction (WP18, 2026-11-29, owner request).** Database, Postgres and SQL are separate modules (doc 04, section "Database, Postgres and SQL modules"). Today the database layer is not built that way: Postgres is referenced directly by 91 projects, by `Bazaar.Server` itself and by two Abstractions projects, and there is no provider-neutral contract. The boundaries are made real first, in waves (doc 04), and only then extracted:

- `codex-alchemist-dev/Module.Database` (namespace `Cdax.Database`, `Cdax.Database.Abstractions` for contracts; no provider package) holds `IDatabase`, `ISqlDialect`, the capability flags, `IMigrationRunner`, `IChangeNotifier`, and the neutral migration types from `Bazaar.Server.Data.Migrations.Abstractions` and `.Data.Migrations`: `MigrationFile`, `IMigrationSource`, the embedded and in-memory sources, `MigrationNamespaces`, the pure planner, the history diff, the exceptions and `SchemaState`. No `Cdax.Core` reference in the contract package: the caller hands the planner the ordered component namespaces.
- `codex-alchemist-dev/Database.Module.Postgres` (namespace `Cdax.Database.Postgres`, depends on `Cdax.Database` and Npgsql) holds the provider: the Npgsql migration runner, the `migrate` command logic, the `NOTIFY` change notifier and the test kit now in `Bazaar.Testing.Postgres` (`Cdax.Database.Postgres.Testing`). Bazaar's constants become parameters (history table name, advisory-lock key, session settings migrations read through `current_setting`, the fixed-settings check) with neutral defaults. The managed server (`Bazaar.Components.ManagedPostgres`) follows once its `DataVolume` dependency sits behind a Postgres-side contract.
- The SQL module stays in Bazaar: the SQL files, the embedded `IMigrationSource`, the `*.Postgres` feature stores and the component-to-namespace mapping.
- Targets are `net11.0` with a `net12.0` advisory CI leg (IncludeNet12); Postgres tests run against the current LTS-equivalent, stable and beta majors (advisory for beta). The Bazaar consumer changes follow in their own PRs through the `external/Module.Database` and `external/Database.Module.Postgres` submodules.

Wire transports and codecs belong to doc 90's work packages; no package here.

## 14. Overlaps with existing docs

- Doc 84 routes one consumer's features; no row is repeated here.
- Doc 49 section 4: R-31 extracts its queue and merge rules into a module; the rules are not reopened.
- Docs 72, 73, 74, 75, 76, 78, 79, 81: reused or extended as the rows state.
- Doc 90: R-30 points to it and adds no design.
