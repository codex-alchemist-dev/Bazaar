# Gap decisions: security, identity, recovery and privacy

Status: DECIDED (owner gap cards, 2026-11-13) for every decision in this doc. The mechanisms under each decision are design intent. Nothing here is built yet: PLANNED.
Depends on: `03-server-host-and-providers.md` (providers, settings registry), `04-postgres-schema-and-migrations.md` (per-person keys, append-only tables), `14-identity-service-and-passport.md` (Identity Service, `ISecretStore`, Passport), `15-security-taint-and-approvals.md` (taint, tiers, approvals, audit, kill switch), `32-remote-access-auth-and-privacy.md` (roles, pairing, sign-in, privacy profiles), `33-backup-dr-and-export.md` (backups, erasure window, export), `09-work-life-simulation.md` (quotas, not money).
Used by: every doc that adds a module, a human or agent data access, a credential, a backup or a personal field.

## Purpose

This doc records the owner's decisions for twelve gaps that the earlier design set did not cover fully: module trust, developer sandboxes, the verified tag, roles, the audit log, disaster recovery, owner recovery, biometrics, retention, secrets, AI agent safety and privacy law. Each section gives the decision (DECIDED), the design consequences that follow, cross-links, and the OPEN details that the owner has not settled.

Principles that apply to every section:

- Overengineered options were chosen on purpose. Where two options are close, the more robust one is the design. A future problem must cause no damage.
- Settings may tighten a floor, never loosen it. Floors are listed per section.
- Legal and privacy exposure settings default to the most protective option and carry a "needs counsel" note. This is not legal advice.
- Each new persistent table, event or setting is registered in its owning doc (see `03` for settings and `15` for audit and quotas).

## Conflicts and overlaps with the existing set

These are flagged, not silently resolved. The owner's 2026-11-13 decision wins, and the older doc needs a change in the same pass.

| # | Where | Conflict | Treatment in this doc |
|---|---|---|---|
| K1 | `32` section 6 (Roles and permissions, PROPOSED) | Fixed principals and a fixed capability table (owner, coworker, agent, service). The owner decided custom roles. | Custom roles win (section 4). Doc 32 section 6 becomes the built-in role templates. |
| K2 | `15` Settings and "Audit log and kill switch" | Audit logs tool calls, approvals, leases, egress and config changes. The owner now requires every data read and write by humans and agents, plus admin and security events. | Scope expanded (section 5). Volume and privacy rules added. Doc 15 needs its audit paragraph rewritten to point here. |
| K3 | `33` Q1, Q2 and Q4 (KEK portability, KEK holders, migration credentials) | Open questions on sealed key copies and holders. | Answered in part by the encrypted recovery bundle (section 6) and the backup-owner quorum (section 7). Doc 33 questions stay open for the KEK custody detail only. |
| K4 | `15` Tier 3 and `32` section 6 | Tier 3 lists passkeys and recovery codes as human-performed. The owner now requires biometric verification for sign-in, recovery and high-risk actions. | Compatible: the owner performs the biometric step on a device. Doc 15 Tier 3 text should cite section 8. |
| K5 | `15` quotas and cost | The owner asks for "token and cost budgets". Resource Economy (money budgets) is REJECTED. Owner chose token and quota budgets only (2026-11-13). | Token budgets are quotas (section 11). Cost is display and analysis only. Resolved as 11.2. |
| K6 | `32` section 9 and `33` (retention) | Retention per category with GC entries kept by default. The owner's retention decision adds legal hold and signed erasure proof. | Compatible. Section 9 adds the hold and the proof. |
| K7 | Verified tag vs `15` "verified ServiceTerms" | Doc 15 uses "verified" for platform terms (Deny on unverified platforms). The owner's verified tag is a marketplace module status. | Two different meanings. This doc uses "Verified tag" only for modules. Doc 15 should rename its term to "terms-checked platform" to avoid confusion. |

## 1. Module trust: signed modules and declared permissions

**Status: DECIDED.** Modules are signed. Every module declares the permissions it needs, and the owner approves those permissions at install.

Design consequences:

- The package manifest is `bazaar-component.json`, the same file as the component manifest (BAZAAR-COMPONENTS.md section 2, owner 2026-11-16, replacing the earlier `bazaar-module.json` name). It also carries the dependency edges, hard and soft (BAZAAR-COMPONENTS.md section 4.1), which the signature covers. Its fields are: module id, semantic version, publisher id, licence (SPDX expression), target API version, dependencies, and a permission list. Every permission has a class (data read, data write, GC post, network host, filesystem path, secret name, UI pane, background job, process spawn, device capability) and a scope.

- **Canonical vocabulary (owner, 2026-11-16):** the permission classes above are the one module permission vocabulary. The client manifest `Capabilities` (doc 41 section 8) is a view of these classes, and each capability maps to one class and one scope as follows: `wire:gc.history` is data read with scope GC; `wire:gc.post` is GC post; `wire:kanban.read` is data read with scope Kanban; `wire:kanban.write` is data write with scope Kanban; `wire:vault.read` is data read with scope Vault; `wire:constellation.read` is data read with scope Constellation; `storage:local` is filesystem path with scope module-local storage, meaning every file below the module's own `local` root (owner card, 2026-11-20); `device:notify` is device capability. The classes network host, secret name, background job and process spawn have no client capability today. A module that needs one declares it in the package, and the client manifest does not carry it.
- **Written form (owner card, 2026-11-19):** a permission is written `class:scope`. The class names are `data.read`, `data.write`, `gc.post`, `network`, `fs`, `secret`, `ui.pane`, `job`, `process` and `device`, in lower case, and no other class exists. The scope names one target (a component, a path or named root, a secret name, a pane, a job, a program, a device capability), with `/` between segments. A scope may end in `/*` to grant everything below that prefix, matched by whole segments: `secret:weather/*` covers `weather/api-key`, not `weather` itself and not `weather-admin/key`. There is no other wildcard: `*`, `fs:*` and `fs:/*` are not permissions. A `network` scope is exactly one host, a lower-case ASCII DNS name or a canonical IP literal, with no port, no prefix grant and no subdomain wildcard. Only `gc.post` may be written with no scope. Each client capability name in the paragraph above is read as its permission (`wire:gc.history` is `data.read:gc`, `wire:gc.post` is `gc.post`, `wire:kanban.read` is `data.read:kanban`, `wire:kanban.write` is `data.write:kanban`, `wire:vault.read` is `data.read:vault`, `wire:constellation.read` is `data.read:constellation`, `storage:local` is `fs:local/*`, `device:notify` is itself). A string that does not follow this form grants nothing at runtime. Dep descriptors keep their own permission ids (doc 42); a dep is not a hosted module and does not pass this gate.
- The package is signed by the publisher key. The server verifies the signature on download, on install and on every start. A module with a bad or missing signature is not installed. Unsigned modules are not installable, with or without a warning. (This is the consequence of "signed modules"; it is not a setting.)
- Publisher keys are registered in the server trust store with a publisher id, a key id and validity dates. First-party modules are signed with keys that stay on the server, per the build flow in `37`.
- Build detail of the two rules above (PROPOSED, implementation of the DECIDED rules; no new owner choice): the signature covers the publisher id, and a package verifies only when its publisher id is the one registered for the signing key. Each registered key also lists the module id prefixes it may sign, matched by whole dot-separated labels (`bazaar` covers `bazaar.weather`, not `bazaarx`); a key with no listed prefix signs nothing. Without this, any trusted publisher could ship an update for another publisher's module. Module ids, versions, publisher ids and permission names are printable ASCII of at most 256 characters, so a look-alike or hidden character cannot change what the owner reads on the approval card.
- Install shows the requested permissions in plain language and the licence. The owner approves the set once per module version. The approval is an audited event (`module.permissions.approved`), signed by the owner's device key (`15`).
- Build detail of the approval check (PROPOSED, implementation of the DECIDED rules; no new owner choice): the stored approval is verified by one adapter, `Bazaar.Install.OwnerApproval`, over the owner device key registry of doc 32 section 5a. It finds the device key named in the row, refuses an unknown or revoked key, and checks the ECDSA P-256 signature over the approval form with the same primitive as the owner-signature verifier. The form carries no nonce and no expiry, because the stored approval is checked again at every start; the single-use payload of section 5a is for actions, not for stored approvals. The publisher trust store is durable: `Bazaar.Install.Postgres` keeps it in `module_trusted_key`, with the same validity dates, revocation and module id scopes as above. Before the owner enrols a key, both fail closed: no registry key means no approval verifies. **Fallback [PROPOSED, 2026-11-30].** Until `Bazaar.Install.Postgres` is composed the host registers `EmptyTrustedKeyStore`, which trusts no key and holds no state, so every package fails the signature check. Keys are public, so the table is not sealed; adding and revoking a key take the acting principal and write `module_trust.key_added` or `module_trust.key_revoked` (ids, validity window and scopes, no key material) to the audit chain through `ITransactionalAuditLog` in the same transaction as the row, so the change and its entry commit or roll back together; with no audit log composed both refuse. Lookups fail closed on any database fault and need no audit log.
- The owner's approval names the module id, the version, the publisher id and the permission set, and only permissions the verified package declares can be approved. Install and every start verify the owner's signature on each stored approval before counting it; a row that does not verify, or that was signed for another publisher's package, grants nothing.
- Any update that widens permissions needs a new approval. Narrowing needs none. Permission diffs are shown in the update card.
- At runtime the module host enforces the approved set. A call outside the set is refused and audited. A module cannot read a secret it did not name, and cannot reach a host it did not name.
- Build detail of the runtime rule (PROPOSED, implementation of the DECIDED rule; no new owner choice): the gate is the module `Bazaar.ModulePermissions`. The host puts a module's verified approved set in force when it starts the module and removes it when it stops it; a set in force is never replaced in place. A request names a class and an exact target, never a pattern. A target with `..`, an empty segment, a backslash, `*`, or a control, format or unassigned character is refused whatever the grants say, and so is a host in a second spelling (trailing dot, port, short or hexadecimal IPv4, IPv4-mapped IPv6). Every refusal is audited as `module.permission.denied` with the module, the class, the reason and the target only when it is clean (a malformed target is recorded by length alone, so a module cannot write text of its choosing into the audit log). At most 100 refusals per module per minute reach the audit log; the rest are counted and the count is recorded with the next refusal. If the audit write fails, the access stays refused. The approved-set check at install and start reads prefix grants the same way: a declared permission below an approved `/*` grant is a narrowing and needs no new approval, and a started module holds the set its own version declares, not the wider set an earlier version was approved for.
- Build detail of "cannot reach a host it did not name" (PROPOSED, implementation of the DECIDED rule; no new owner choice): a module's HTTP requests go through `Bazaar.ModulePermissions.Http`. The host of each request, and again the host each connection really dials, must be granted. Redirects are returned to the module, not followed, so each hop is its own check. A granted name must resolve to public addresses only; an answer that includes a loopback, private, link-local (cloud metadata), carrier NAT or multicast address refuses the name, which closes DNS rebinding into the server's own network. A module that needs a private address declares the IP literal, so the owner sees it on the approval card.
- Build detail of the `fs` class (PROPOSED, implementation of the DECIDED rule; no new owner choice): a module's file access goes through `Bazaar.ModulePermissions.Fs`. The module names `root/segment/segment`, where the root is a name the host supplied and the module never sees a host path. The full module path is demanded from the gate before any other rule can refuse it, so every refused call is audited, then resolved under the root; a path with `..`, a backslash, a colon, a trailing dot or space, a control character or a Windows device name is refused on every OS, as is any path through a symbolic link, junction or other reparse point. One `fs` grant covers reading and writing, since this doc has one class. A call touches only the path it names: a move takes one file and never a directory, and a directory is created one level at a time. The host's roots may not be a filesystem root or contain one another. Path length, segment count, whole-file size and directory listing size are limited; a write stream refuses any growth past the per-file limit, and each root has a byte quota (counted by the instance, measured on first write).
- Build detail of "cannot read a secret it did not name" (PROPOSED, implementation of the DECIDED rule; no new owner choice): a module reads secrets only through `Bazaar.ModulePermissions.Secrets`. Each read is demanded from the gate as a `secret` access on the name the module gave, and a refused name never reaches the secret store, so a module cannot probe which names exist. The store is asked for one name in the installation scope, `mod_<moduleId>_<segment>.<segment>`, as a host component named `module.<moduleId>` with the purpose `module.secret.read`, so an approval of `secret:weather/*` can never name another module's or a platform secret. A module id is dot-separated labels; labels and name segments use lower-case letters, digits and hyphens only, which keeps the mapping one-to-one (an id of at most 64 characters, a name of at most 58), and the prefix `mod_` is reserved for modules: an operator must not give a platform secret a name that starts with it. A store failure reaches the module as one generic refusal with no store message.
- Build detail of the `process` class (PROPOSED, implementation of the DECIDED rule; no new owner choice): a module starts a program only through `Bazaar.ModulePermissions.Process`. The scope of a `process` permission is a program name from a catalog the host supplies (`process:tools/ffmpeg`), never a host path, so a grant can only start something the host offers. Each run is demanded from the gate first, so every refused run is audited and an ungranted name does not show which programs exist. The module's arguments are passed one by one with no shell. The program gets the catalog's working directory and an environment built from a short allowlist (search path, system root, temp, locale, time zone) plus what the catalog sets: never the server's environment, the server account's profile folders or loader hooks. Limits on argument count and length, input, kept output, programs at once (one more is refused, not queued) and run time; at the time limit or on cancel the whole process tree is killed. Refusals are fixed sentences with no host path. The runner does not confine the program: it runs under the server account, so the host offers only programs it trusts with module-chosen arguments, and confined execution stays with the sandbox providers of section 2.
- Modules run in the process model of their tier (see section 2 for developer sandboxes, and `03` for the host). Production modules run in the server host, with the permission gate in front of every service they receive.

Cross-links: `03` (module host, providers), `15` (`ToolDispatcher`, capability classes), `37` (signed releases, packaging), `14` (secret names for modules), section 3 (verified tag).

OPEN: none for the decision. Implementation choice of signature algorithm and certificate chain format is for the spike in `35`.

### 1.1 Host-service shapes for the remaining permission classes [PROPOSED]

**Status: PROPOSED.** Implementation detail of the DECIDED rule "the module host enforces the approved set"; it adds no permission and no owner choice. The docs name the classes `data.read`, `data.write`, `gc.post`, `ui.pane`, `job` and `device` but not the services behind them, so these shapes are proposed here and live in `Bazaar.Server.ModuleHost.Abstractions`. Doc 41 section 8 and the client manifests are silent on them and stay so.

- **One shape per service.** A module is handed an `IModuleHostServices` made for its id by `IModuleHostServicesFactory`, which the module host calls after it puts the module's set in force. Each service interface carries no module id. A permission guard is a decorator over the same interface: it holds the module id, asks `IModulePermissionGate.Demand` for one exact access, then calls the real service. The guard fails closed once the module is deactivated.
- **Access each guard demands.** `IModuleData.ReadAsync` needs `data.read` with the component as the target; `WriteAsync` needs `data.write` with the component as the target. `IModuleGcPoster.PostAsync` needs `gc.post` with no target, because an unscoped `gc.post` grant covers only an access with no target (`ModuleGrant`); a GC-scoped `gc.post` is not part of this proposal. `IModulePaneRegistry` needs `ui.pane` with the pane id. `IModuleJobScheduler` needs `job` with the job name. `IModuleDeviceAccess` needs `device` with the capability name (`notify` for `device:notify`).
- **Data.** Components that offer data implement `IModuleDataSource` (component name, read, optional write); `IModuleData` routes by component. The records are JSON in the component's own shape. The component validates a write; the guard only checks the permission. Doc 48 names four components (GC history, Kanban, Vault, Constellation); each owner decides whether to offer a source.
- **GC post.** The author is the module's own system identity and the source trust is fixed by the host; a module cannot name either. Idempotent by client message id per module within the GC (doc 01 `AppendAsync`).
- **UI pane.** The server records the declaration and tells clients which pane kinds exist. The client decides whether to load one (doc 41b); the module never draws.
- **Job.** A queued run on the host's `job` table (doc 03). The handler runs inside the host under the module's own approved set. Idempotent by key. The host clamps the due time.
- **Device.** A relay to a connected client. Delivery can fail when no device takes it; that is a result, not an error.
- **The guards (built).** `Bazaar.ModulePermissions.HostServices` holds `GuardedModuleHostServicesFactory`, an `IModuleHostServicesFactory` over the factory of the real services. Every call demands its one access first and nothing is cached, so services handed out earlier are refused once the module is deactivated and follow the set in force now. A read grant never allows a write. The factory refuses real services made for another module id, a missing service, and a job ticket the real scheduler returns for another job name. The real services stay responsible for keeping one module's panes, job runs and posts apart from another's: the gate decides whether a module may use a name, not who owns the record behind it. `ModuleDataRouter` is the unguarded `IModuleData` that routes to the `IModuleDataSource` of exactly the named component and refuses an unknown component or a write to a read-only one.
- **OPEN:** the author identity a module posts as; whether `gc.post` should ever be scoped to a GC; and the job handler registration seam (the scheduler shape here queues runs only).

## 2. Developer sandboxes (full tier)

**Status: DECIDED.** The developer sandbox is the full tier: process isolation, operating system confinement, a fake-data test company, WebAssembly or a virtual machine by module type, and every sandbox action audited.

Design consequences:

- Each sandbox run starts a separate process for the module under test. The process is confined with the platform's strongest mechanism through a provider interface (`03`): on Linux, namespaces, seccomp, cgroups and Landlock; on Windows, a job object with restricted tokens and an AppContainer where available. OS providers are implemented separately, and the sandbox refuses to start on an OS whose provider is not tested.
- The execution engine is chosen per module type. Pure logic and data transforms run in WebAssembly with no host imports except the granted permissions. Modules that need native code, a runtime or an engine plugin run in a virtual machine from the agent VM image family (`16`) or a dedicated sandbox VM.
- The fake-data test company is a generated company. It contains synthetic people, agents, GCs, DMs, repositories, Vault pages, mail and secrets with canary values. It never contains real data. The sandbox company is created from a template by the same provisioning path as real installs (the server setup path in `27` and `36`). Its network egress is blocked except to named test endpoints.
- Every action in a sandbox run (system calls where the platform allows, host API calls, file access, network attempts, permission checks) is written to a sandbox audit stream. The stream is attached to the module's verified-tag run (section 3).
- A sandbox run cannot write to a production company. The sandbox database is a separate schema with a separate role. Promotion to production goes through the normal install path.
- Module authors get the same runner from the CLI and from the Bazaar clients. Runs are replayable (section 11).

Built status: PLANNED. The spike for the sandbox per OS is listed in `35`.

OPEN: the exact VM image for sandbox runs (shared with `16` golden images). Not a blocker for the decision.

### 2.1 Module shape and enforcement rules (PROPOSED, 2026-11-18)

**Status: PROPOSED.** The decision above is binding; this section fills the gaps the owner left (module split, verdicts, enforcement order). Nothing here relaxes a DECIDED item. Built status of this slice: the platform-neutral core is built; the OS confinement providers, the WebAssembly engine and the VM engine are not (they stay behind the interfaces below and the runner refuses to start without a tested one).

Projects (named per doc 40; neither references `Bazaar.Server.csproj`):

- `Bazaar.Server.DevSandbox.Abstractions`: the contracts. `SandboxRunSpec`, `SandboxPermissionGrant`, `SandboxAction`, `SandboxAuditEvent`, `SandboxRunResult`, `SandboxVerdict`, and the seams `ISandboxRunner`, `ISandboxConfinementProvider` (one per OS), `ISandboxEngine` (WebAssembly or VM), `ISandboxCompanyFactory`, `ISandboxAuditTrail`.
- `Bazaar.Server.DevSandbox`: the platform-neutral core. Policy engine, hash-chained audit stream, deterministic fake-data company generator with canary values, canary detector, production isolation guard, the runner, replay, and the DI registration `AddBazaarDevSandbox`.

Enforcement rules (all fail closed):

1. **Deny by default.** Every action (host call, file access, network attempt, secret read, permission check) is decided against the module's approved permission grants (doc 48 section 1 classes) and the run's egress allowlist. An action with no matching grant is recorded as denied and is a violation.
   Targets are canonicalised lexically before matching (no file-system access). A target that is empty, holds a control, format or separator character, a backslash, an empty segment (`//`) or a `.`/`..`-only segment is denied as `invalid-target`; a prefix grant `a/b/*` matches whole `/`-separated segments only; a network target must be a plain DNS name (ASCII case folded; no trailing dot, port, userinfo, Unicode label) or a canonical IP literal. These are the module permission gate's rules from section 1, read by the same code (`SandboxTargetRules` calls `ModuleTargetRules`), so a sandbox run and the running module never read one target two ways: a target holding `*`, the replacement character U+FFFD or more than 4,096 characters is `invalid-target`; a prefix grant does not cover its own prefix (`a/b/*` covers neither `a/b` nor `a/b/`); `/*` and a grant with `*` anywhere else cover nothing; an IPv4-mapped IPv6 host is refused. A bare `*` grant target matches every clean target of its class; it exists only in a sandbox specification and is not a module permission. The stored audit head hash is the only proof against truncation of a chain; verify with it (`HashChainedAuditTrail.VerifyEvents(events, head)`).
2. **Any violation fails the run.** The verdict is `UndeclaredAccess`. The run is not retried and the Verified tag check `MonitoredSandboxRun` (section 3) is `Failed`. A run that did not complete (`TimedOut`, `Refused`, `Error`) is `Pending` for the tag, never `Passed`.
3. **Canaries.** The test company's secrets, mail and Vault pages carry canary values (random per run, derived from the run seed). Any canary seen leaving through a network attempt, a host call argument or a file write is verdict `CanaryTriggered`, which also fails the run and is audited as a high-severity event.
4. **Egress.** Network egress is blocked except to named test endpoints in `SandboxRunSpec.EgressAllowlist`. An attempt to anything else is a recorded, denied violation. The list may only be empty or contain test endpoints; a production host name in it is refused when the spec is validated.
5. **Production isolation.** A run uses its own database schema `sandbox_<run id>` and role `sandbox_<run id>`. The isolation guard refuses a spec whose connection target, schema or role names a production company, and refuses any action that targets a non-sandbox schema.
6. **Provider gate.** The runner starts a run only when an `ISandboxConfinementProvider` for the host OS is registered and reports `Tested = true`, and an `ISandboxEngine` for the module type is registered. Otherwise the verdict is `Refused` with the reason. There is no unconfined fallback.
7. **Audit.** Every action and decision is appended to a per-run audit stream: a hash chain (each event carries the previous event's SHA-256; the head hash is stored with the run result). The stream is the evidence attached to the verified-tag run. It is append-only; a broken chain on read fails verification.
8. **Replay.** A run's stream replays through the policy engine with the same grants and allowlist and must yield the same verdict. A replay that differs is reported as `ReplayMismatch`.
9. **Limits.** Wall-clock timeout and memory ceiling per run come from operator settings with safe defaults (timeout 300 s, memory 512 MB); settings may tighten, not loosen below the floor in section 1.

#### WebAssembly engine (PROPOSED, 2026-11-18)

Project `Bazaar.Server.DevSandbox.Wasm` implements `ISandboxEngine` (Kind = Wasm) as `WasmSandboxEngine`, behind three seams: `IWasmRuntime` (reads a module's declared imports; instantiates it with a supplied `IWasmHostImports` under a memory and fuel limit), `IWasmHostImports` (the host side; each call is an import name and a string argument) and `IWasmModuleSource` (module bytes by id and version). Catalogue rule: `WasmImportCatalogue` is a fixed table of import name to (action kind, permission class), for example `bazaar.vault_read` to HostCall `vault.read`. A declared import is linked only if it is in the table and the spec grants its class. Any other import is not linked, is reported as a `PermissionCheck` action (so the runner records a denied violation), and the module is then never instantiated. Every import call is yielded to the runner before it is serviced; a denied call is never serviced. Results come only from the sandbox test company. `spec.MemoryLimitMb` and a fuel budget are passed to the runtime. Runtime choice (PROPOSED, coordinator on the owner's behalf, 2026-11-18): **Wasmtime**, through the Bytecode Alliance .NET binding (NuGet `Wasmtime` 50.0.1), in the separate project `Bazaar.Server.DevSandbox.Wasm.Wasmtime` (`WasmtimeRuntime : IWasmRuntime`). Per doc 42 it is a dependency tagged **Deps** and **3rd party** (origin third-party, code by the Bytecode Alliance; it bundles the native Wasmtime library; licence Apache-2.0 with LLVM exception, AGPL-compatible per doc 42 D8). Why: fuel metering (instruction budget, out-of-fuel traps), a Store limiter that caps linear memory, import-only linking (nothing is available to a module unless the host defines it; WASI is opt-in and is never enabled), epoch interruption for cancellation, and a sandbox-by-design runtime from a security-focused foundation. Fail-closed rules: fuel on; no WASI; no default or stub host functions; a declared import that is not linked, is not a function or has the wrong signature refuses instantiation (exception, never Completed); compile errors and traps map to Trapped, fuel exhaustion to FuelExhausted, an initial memory above the cap to MemoryLimitExceeded (a `memory.grow` beyond the cap returns -1 to the guest and the cap holds). Guest ABI: the module exports `memory` and `alloc(len: i32) -> i32`; every import is `(ptr: i32, len: i32) -> i64` taking a UTF-8 string and returning `(resultPtr << 32) | resultLen`; the entry point is `() -> ()` or `() -> i64` with the same packing (full text in the XML docs of `WasmtimeRuntime`). Not marked AOT-compatible: the binding is not trim or AOT annotated. OPEN: the owner's confirmation of this runtime choice.

#### VM engine and sandbox VM profile (PROPOSED, 2026-11-18)

Project `Bazaar.Server.DevSandbox.Vm` implements `ISandboxEngine` (Kind = Vm) as `VmSandboxEngine` for modules that need native code or a runtime. It references only `Bazaar.Server.DevSandbox.Abstractions` and meets the VM stack through five narrow seams it defines: `ISandboxVmModuleSource` (image, bundle and entry command by module id and version), `ISandboxVmHost` (create, start, stop, retire; all idempotent), `ISandboxVmMounts` (attach the module bundle read-only, attach one scratch mount read-write, detach all), `ISandboxVmEgress` (apply the test allowlist, block all) and `ISandboxVmGuestChannel` (run the entry command in the guest and stream the guest-reported actions).

**The sandbox VM profile is a preset over doc 16's two images, not a third VM** (doc 16: restore and sandbox roles are profiles on the same two images). It is:

- Image: the Windows or Linux golden image, chosen by the module's host requirement.
- Headless.
- No Soul mount and no workspace mount, ever. The mount seam has no method for them. Exactly two mounts: one read-only module bundle and one read-write scratch.
- Egress: the spec's test allowlist only (hosts ending in `.test`), or block-all when the list is empty.
- Ephemeral: the VM is created for the run and retired after it. No checkpoint reuse, no reuse between runs.
- The only company data in the guest is the `SandboxTestCompany` records, delivered through the scratch mount.

Order, all fail closed: create, attach both mounts, apply egress (or confirm block-all), start, run the module. If a mount or the egress step fails, nothing starts and the engine throws (the runner records `Error`). Egress is always in place before the module can run. Teardown runs in a `finally`, including on cancel, a guest failure and a violation: block all egress, stop, detach all, retire; each step is tried even when another failed, and retire is retried once. A violation makes the runner stop consuming actions, which triggers that teardown at once. Guest reports are data: the engine yields them unchanged and only the runner decides policy. A VM id seen before is refused.

Adaptation (not built): once `Bazaar.Server.VmEgress` and `Bazaar.Server.VmMounts` merge (names from PR #767), `ISandboxVmEgress` is adapted onto `IEgressPolicy.ApplyAsync` and `BlockAllAsync`, reusing `EgressRules` as the allowlist type, and `ISandboxVmMounts` onto `IMountManager` (`AttachAsync`, `DetachAsync`, `DetachAllForAgentAsync`) with a bundle mount and a scratch mount; `ISandboxVmHost` is adapted onto `Bazaar.Server.Vms`. Until then only fakes exist. OPEN: the real guest channel and the sandbox image contents.

Host wiring (PROPOSED): `AddBazaarDevSandbox` always runs and registers the runner and the company factory. `AddBazaarDevSandboxLinux`, `AddBazaarDevSandboxWindows` and `AddBazaarDevSandboxWasmtime` each add their provider or engine only when the matching launch plan or module source (`ILinuxSandboxLaunchPlan`, `IWindowsSandboxLaunchPlan`, `IWasmModuleSource`) is already registered, and the provider extensions only on their own OS. With nothing registered, every run is refused (fail closed, no unconfined fallback). Order matters: register the plan or source first. The Wasm module source is not built yet. Until the module packaging format is decided, the Linux launch plan is operator-configured (`ConfiguredLinuxLaunchPlan` and `ConfiguredWindowsLaunchPlan`, registered with `AddBazaarDevSandboxLinuxConfiguredPlan` and `AddBazaarDevSandboxWindowsConfiguredPlan`): a module root laid out as `<root>/<moduleId>/<version>`, one runner executable, and argument templates with `{module}` and `{work}`; ids that could leave the root and modules that are not installed are refused.

OPEN (new, not blockers): OS provider implementations (spike per OS in `35`), the WebAssembly engine choice, the VM image (above).

### Linux provider (PROPOSED)

**Status: PROPOSED.** Project `Bazaar.Server.DevSandbox.Linux` implements `ISandboxConfinementProvider` for Linux. It has two modes and reports which one it proved.

**Mode 1, namespaces and rlimits (default).** util-linux `unshare` (user, net, pid, mount, ipc, uts; `--fork --kill-child --mount-proc`) wrapped by `prlimit` (address space, CPU time, process count, open files), an empty environment except PATH, an empty private working directory, and a closed stdin. It does not confine file system access (the module still sees the host file system) and its memory limit is an address-space limit, not a cgroup. `HardeningLevel` is `namespaces+rlimits`.

**Mode 2, hardened (optional, owner decision through the coordinator).** Setting `LinuxConfinementOptions.HelperPath` runs every module through `Bazaar.Server.DevSandbox.Linux.Helper`, a small executable, because .NET cannot run code between fork and exec. The launch is `prlimit ... unshare ... <helper> --policy <file> --delete-policy-after-read -- <target> <args>`. The helper, in this order:

1. reads the JSON policy (source-generated `System.Text.Json`, unknown properties and bad paths are errors) and deletes the file before it restricts itself;
2. sets `PR_SET_NO_NEW_PRIVS` and verifies it;
3. builds a Landlock ruleset for the highest ABI the kernel reports (rights masks degrade per ABI, see the helper's `LandlockRights`): read and execute only under the policy's read paths (the target's directory, the system library directories, `/proc/self`, plus any the launch plan names), read, write, create and remove only under the per-run work directory, plus the fixed devices `/dev/null` (read and write), `/dev/zero`, `/dev/urandom` and `/dev/random` (read). From ABI 4 TCP bind and connect are handled with no rules (denied); from ABI 6 abstract unix sockets and signals to processes outside the domain are scoped. **If Landlock is unavailable the helper exits 70 and the target never runs; there is no silent downgrade**;
4. sets `RLIMIT_CORE` to 0 and installs a seccomp-bpf allow list with `SECCOMP_FILTER_FLAG_TSYNC`: the program checks the architecture first (x86_64 and arm64 only; anything else is killed, and so are x32 syscall numbers), has explicit kill rules for ptrace, mount, umount2, pivot_root, unshare, setns, bpf, perf_event_open, keyctl, kexec, module loading, the socket family, open_by_handle_at, process_vm_readv/writev, userfaultfd and more, answers `clone3` with ENOSYS so libc falls back to `clone`, allows `clone` only without a namespace flag, allows `ioctl` and `prctl` only for a short list of commands, then the documented base set for a computation-only process, and ends with `SECCOMP_RET_KILL_PROCESS` as the default action. A policy can add only names from a small optional catalogue and never a denied one;
5. as its last step before exec applies `RLIMIT_AS` from the policy (the helper's own .NET runtime reserves more address space than a module limit, so `prlimit --as` is not used in this mode), marks every descriptor above stderr close-on-exec, and `execve`s the target with an environment that holds only PATH.

Landlock and seccomp are inherited across exec and by every child. Limits, stated plainly: Landlock restricts by path, not by content; the memory limit is still an address-space limit; the allow list is for computation-only modules, so a module that needs network, `ptrace` or similar cannot run in this mode; `/proc/self` in the policy names the exec'd process only, not its children; the helper needs a .NET runtime (or an AOT build) on the host and its start-up environment (for example `DOTNET_ROOT`) comes from `LinuxConfinementOptions.HelperEnvironment`, never from the module's environment.

**Self-test.** The provider reports `Tested` only when a startup self-test proved, by launching probes through the real command line, that unshare works, only loopback is visible, the module is pid 1, the address-space limit is applied, and, in hardened mode: `no_new_privs` is set, a seccomp filter is active in the exec'd target, Landlock denies reading a file and writing a file outside the allowed paths (a canary directory the probe may not enter), the work directory and a nested fork and exec still work, and the helper's `--self-test socket` is killed by SIGSYS. If any check fails, or the helper or Landlock is missing, `Tested` is false with a reason, `HardeningLevel` stays `namespaces+rlimits` and the runner refuses to start (rule 6). `HardeningLevel` is `namespaces+rlimits+landlock+seccomp` only when every hardening check passed on this host.

OPEN: a native-AOT build of the helper (no runtime dependency, no JIT), and a per-module extension of the seccomp optional catalogue.

### Windows provider (PROPOSED)

**Status: PROPOSED.** Project `Bazaar.Server.DevSandbox.Windows` implements `ISandboxConfinementProvider` (Os = Windows) as `WindowsConfinementProvider`. Windows-only APIs are allowed in this project because it is the provider; every Win32 call sits behind the internal seam `IWindowsConfinementApi` (real implementation `Win32ConfinementApi`, source-generated `LibraryImport` against kernel32, advapi32 and userenv, libraries loaded from System32 only), so the project compiles and its unit tests run on any host with a fake. **Built, but never run on Windows by its author: the first run of the real-API tests and the self-test on the owner's PC is the first verification.**

Launch order (`WindowsLauncher`, shared by the provider and the self-test, all fail closed):

1. create an unnamed **job object**: kill-on-close, `ActiveProcessLimit` (option `MaxProcesses`, default 32), per-process and whole-job committed memory limits from `spec.MemoryLimitMb`, a job CPU-time limit from `spec.TimeoutSeconds`, die-on-unhandled-exception, no breakaway flags, and every UI restriction (handles, clipboard read and write, system parameters, display settings, global atoms, desktop, exit windows);
2. create an **AppContainer profile** for the run with **no capabilities** (so no network and no file access outside what its own SID is granted); the name is `bazaar.sbx.<run id, at most 32 chars>.<16 random hex>`;
3. create an empty per-run work directory and replace its access list (`SetNamedSecurityInfo`, protected, no inherited entries) with: current user and SYSTEM full control, the AppContainer SID modify access, inherited by everything created inside;
4. build the command (the launch plan; `C:\` style absolute path only, no `..`, no UNC, and `.bat`, `.cmd` and `cmd.exe` are refused because a shell reparses arguments), the command line from an argument vector with the Windows quoting rules (`CommandLineToArgvW` and C runtime: a quote is escaped, backslashes before it are doubled, trailing backslashes in a quoted argument are doubled, the program name is always quoted), and the environment block (`SystemRoot`, and `TEMP` and `TMP` set to the work directory; no `PATH`, nothing from the host);
5. `CreateProcessW` with `CREATE_SUSPENDED`, `EXTENDED_STARTUPINFO_PRESENT` and `PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES` (no capabilities) plus `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` (only the three standard handles are inherited), cwd the work directory, standard input the NUL device, output and error as pipes;
6. assign the suspended process to the job, **then** resume it. A process never runs before it is in the job.

On any failure at any step everything created so far is torn down (process terminated, job closed, profile deleted, work directory deleted). **Kill** is `TerminateJobObject`, then a wait. **Dispose** is idempotent, runs every cleanup step even when one fails, and closing the job handle is the backstop (kill-on-close).

**Restricted-token fallback.** When AppContainer is unavailable (Windows older than 8), the launcher can start the process with `CreateRestrictedToken` (`DISABLE_MAX_PRIVILEGE`) through `CreateProcessAsUserW`, still in the job. This does not deny file or network access, so it never makes the provider tested: `HardeningLevel` reports `job+restricted-token` and `Tested` stays false (the runner refuses, rule 6). It exists so the job properties can still be proved and reported honestly.

**Self-test.** `Tested` is true only when a startup self-test proved, by launching real probes through the same sequence, on this host: (a) closing the job handle kills its process; (b) a child of the job process is in the job and the job allows no breakaway; (c) an AppContainer process can neither read nor write a canary file outside its work directory but can write inside it; (d) it cannot connect to a TCP listener (a control connection from the host must first succeed, and `curl.exe` must end with exit 7 or 28, so a failure to start proves nothing; the listener binds a non-loopback address when the host has one, else loopback); (e) the job reports the requested memory, active-process, CPU-time and UI limits when queried back. The memory limit is proved by reading it back, not by allocating past it. A missing `cmd.exe` or `curl.exe`, a non-Windows host, or any exception means `Tested` is false with a reason; the self-test never throws. `HardeningLevel` is `job+appcontainer` only when every check passed, `job+restricted-token` for the fallback, else `none`.

Limits, stated plainly: the AppContainer has no network, but loopback is also blocked only by AppContainer's own rules (the probe uses a non-loopback address where one exists); the executable and its dependencies must be readable by `ALL APPLICATION PACKAGES` (system directories and Program Files qualify) or live in the work directory, and nothing outside the work directory is ever granted to the AppContainer; the CPU limit is job-wide user-mode time, wall-clock timeout remains the runner's job; the process cannot use the desktop (no window station is granted); a service running as a low-privilege account must be able to create AppContainer profiles and set an access list on its work root.

OPEN: verification on a real Windows host (the author had none); an LPAC (less privileged AppContainer) option; a per-module capability list for modules that need a named network capability (none are allowed today); Windows Server Core behaviour (`curl.exe` presence).

#### Command runner profile and WFP alternative (PROPOSED, 2026-12-10, owner pending)

Needed by doc 17 "Confined runner": a build and test runner over this provider (`Bazaar.Server.Verification.Confined`, implementing `IProcessRunner`). The AppContainer above has no network, which blocks package restore. Idea from Anthropic's published sandbox-runtime Windows design (Apache-2.0; no code copied), recorded here as an alternative to be proved by a spike on the owner's PC, not adopted:

- run the command as a **dedicated local user** with a **write-restricted token**, in the same job object;
- confine the network with a **Windows Filtering Platform filter keyed on that user's SID**, permitting only loopback to a host-controlled egress proxy (doc 16), so the allowlist stays server-side;
- a **start-up self-probe** that fails closed: the runner starts only after real probes show a write outside the work directory fails and a connection to a non-allowlisted address fails; otherwise `Tested` is false and the runner refuses (rule 6 stays: no unconfined fallback).

Known limits to record in the spike report: SMB shares and WSL are not confined by the filter; anonymous-token impersonation paths; Schannel TLS clients (.NET `HttpClient`, NuGet, winget) cannot complete HTTPS inside the restricted token, so restore must go through a host-side cache or the proxy; the provider needs rights to create a local user and install a filter, which the service account may not have (installer step, owner approval).

**Enforcement-completeness report.** Each confinement provider (this one, the Linux twin, and the VM providers of doc 16) reports per promise (file write, file read, network, process count, memory, CPU, UI, token) whether it is `Full`, `Partial` (with the reason) or `None`. `HardeningLevel` stays the summary. The runner and a check run record the report, so a verdict never claims more confinement than the host gave. Linux and VM providers are listed in the report format only; their changes are separate work.

## 3. Verified tag

**Status: DECIDED.** The marketplace shows a Verified tag on a module version after automated checks, a human review and a monitored sandbox run. A later version that fails any check has its tag revoked automatically. Unverified modules can be installed with a warning.

Design consequences:

- The automated checks are: licence (SPDX detection, compatibility with AGPL-3.0 under the AGPL module exception (owner decision, 2026-11-13), and the dependency licences), malware (static scan of every file, plus a signature-based scanner behind an interface), vulnerabilities (SBOM against an advisory feed, see `37`), and signature (valid publisher key, unrevoked, within validity).
- The human review is recorded per version: reviewer identity (a human with the reviewer role, section 4), date, scope reviewed, and the findings list. An agent's review never counts for the tag. The owner's standing is the same as other reviewers unless the owner delegates otherwise.
- The monitored sandbox run (section 2) is the dynamic check. Undeclared access (a call, host, file or secret outside the approved permissions) fails the run.
- The tag is per module version. Results are stored with the run's audit stream. The marketplace shows the checks as a list with the date of each.
- Auto-revocation: when a later version of a module fails a check, the tag is removed from that module line from that version onward. Installed copies show a revoked notice. Installed copies keep working unless the owner's update policy (carried by `37`) or the permission approval says otherwise. The revocation is audited and the publisher is notified.
- Unverified modules can be installed. The install card shows a warning, the licence, the permission list, and the reason the tag is missing. The warning cannot be disabled by a setting. The owner can set a company rule to refuse unverified modules (a tightening, allowed by the setting floor rule).
- The verified tag never bypasses the permission approval. It is information for the owner's decision.

Built status: PLANNED.

OPEN: the reviewer pool for a public marketplace and the reviewer SLA. These depend on the marketplace launch, which is outside this doc.

## 4. Roles (custom)

**Status: DECIDED.** Roles are custom. The owner defines roles as named sets of capability grants over scopes. Built-in templates ship as starting points.

Design consequences:

- A role is a row in a `role` table with a name, description and a list of grants. A grant is (capability, scope). Capabilities are the same classes as the tool dispatcher uses (`15`), plus administrative capabilities (`admin.members`, `admin.devices`, `admin.privacy`, `admin.backups`, `admin.modules`, `admin.roles`, and so on).
- Scopes are: instance, company, GC, GC tag, module, repository, or an agent group. A scope grant covers its children.
- Built-in templates are: owner, coworker, reviewer, read-only observer, and agent. These mirror the table in `32` section 6 and are copies that the owner may edit. The owner role is protected: the owner always keeps the floors in section 4.1.
- Principal kinds are unchanged: human, agent, service. A role is granted to a principal. Agent principals may hold roles, but a role that carries human approval (`15` Tier 2 approval) cannot be granted to an agent. This is a floor.
- Every change to a role, a grant or a membership is audited with the actor, the diff and the time. Changes take effect at the next request, with no caching longer than the token lifetime.
- Role changes that widen a grant on a human principal require the owner, the signed approval (`32` section 5a) and a biometric check (section 8).

### 4.1 Floors (not settings)

- At least one human owner exists at all times. The last owner cannot be removed except by the recovery flow (section 7).
- No role can read audit data that is hidden from the owner, except the owner.
- No role can grant itself or another principal an approval capability.
- Agents never hold `admin.*` capabilities.

Built status: BUILT as `Bazaar.Roles.Abstractions` and `Bazaar.Roles` (migration `roles/0001`). Doc `32` section 6 is updated to point here.

Implementation notes (in force):

- The approval capability is named `approve`. It sits in the owner template at instance scope. Only a human who holds it grants it, never to themselves, and never to an agent or service. This is how "no role can grant itself or another principal an approval capability" is read: the capability passes only from a human approver to another human.
- The owner role keeps `admin.roles` and `approve` at instance scope, cannot be deleted, and always has at least one human holder (the removal check and the delete are one locked step in the store). The first human owner is set once, atomically.
- A change that widens a human's grants goes through `IGrantWideningGate`. The shipped gate refuses everything until the approval and biometric modules plug in (fail closed).
- A change that widens a human's grants goes through `IGrantWideningGate`. With no `IOwnerSignatureVerifier` registered the gate refuses everything (fail closed). With one, `OwnerSignedWideningGate` approves only a human actor who carries the owner's signed approval (`RoleActor.Approval`): action `roles.widen`, signed by that same person, with an args hash that binds the actor, role, person and sorted grant set (`WideningArgs.Hash`), accepted by the shared verifier (key, owner, expiry, single-use nonce). The biometric check (section 8) is the `IWideningBiometricCheck` port. Until the biometric module registers one the signature alone decides, the same layering as the legal-hold decision (owner card 2026-11-16); once one is registered every registered check must pass.
- Templates are inserted only when missing, so owner edits survive a restart.

OPEN: none for the decision. The default set of built-in templates is a list the owner can change in the setup wizard.

## 5. Audit log

**Status: DECIDED.** The audit log is tamper-evident. It uses a hash chain, signed checkpoints, external anchoring with Merkle inclusion proofs, and a multi-sink design. It records admin and security events, and every data read and write by humans and agents.

Design consequences:

### 5.1 What is recorded

- Admin and security events: sign-in, pairing, device change, role change, grant change, approval request and decision, lease issue and revoke, mount attach and detach, canary hit, kill-switch event, module install, permission approval, setting change, backup, restore, erasure request and erasure proof, legal hold, export.
- Data events: every read and write of a data object by a human or agent. The object is recorded by id and type, never by content. A read record holds: principal, session, tool or route, object id and type, purpose tag when given, result count, taint tags (`15`), and the time.
- Data reads are batched into compact rows. A bulk read of a large range records one row with a range descriptor and count, plus a row per object for objects that are personal. The rule is that every object a human or agent touched can be reconstructed.
- Changes to content (GC messages, Vault pages, Kanban) are recorded with the version id, not the content. Content versions already exist in the append-only tables (`01`, `18`).

### 5.2 Chain and checkpoints

- Each audit row carries `seq`, `prev_hash` and `row_hash`. The row hash covers the row fields after field encryption (section 5.5), so erasure of an encrypted field does not break the chain.
- Every N rows or T minutes (both settings), the audit service writes a checkpoint. A checkpoint holds the chain head, the row count, a Merkle root over the rows since the last checkpoint, and a signature by the audit signing key. The signing key is held by the Identity Service (`14`) and is never readable by agents.
- Checkpoints are signed daily as a minimum, in addition to the size and time rule.
- A verifier (a CLI and a Kodo check, PLANNED) recomputes the chain from any starting checkpoint and reports the first mismatch.

### 5.3 External anchoring and Merkle proofs

- Each checkpoint hash is anchored to at least one external target. Targets are pluggable: an RFC 3161 time-stamp authority, an operator-controlled offsite Git remote, or a public transparency log. The operator chooses one or more. The shipped default is one RFC 3161 target and one offsite Git remote, both configurable. Anchors are outbound only (`33`).
- A Merkle inclusion proof can be produced for any row against an anchored checkpoint. The proof is exported as a file the owner can verify offline with the verifier.
- **Outbound HTTP [PROPOSED, 2026-11-30].** External anchor targets that use HTTP share the `audit-anchor` client of the resilience layer (30 s total, 2 retries of safe calls, a breaker, a cap of 4). A refused call by an open breaker is an anchor failure like any other: audited, alerted, anchored at the next success. Doc 05 "Outbound resilience".
- Anchor failures are audited and raise an alert. Chain writing continues; the gap is anchored at the next success.

OPEN: the default external target set and the public transparency log choice. The owner has chosen anchoring, not the vendor. Needs counsel for any target outside the operator's control.

### 5.4 Sinks, replica and views

- Multi-sink. The primary sink is an append-only Postgres table (`audit_log`, `15`) under a role with no UPDATE or DELETE. Secondary sinks are optional: a signed daily file export (`15`), a syslog or OpenTelemetry stream, and an optional encrypted offsite replica. The replica is encrypted with a key held by the owner (`33` recovery bundle key class).
- The replica is write-only from the server. The server cannot read back from the offsite copy except through the verifier.
- Built in part (module `Bazaar.Server.AuditSinks`, doc 40): the sink ports, the four sinks and the fan-out dispatcher with cursors, backoff and failure audit. The host adapters (cursor table, chain reader, transports, offsite uploader) are not built.
- Role-scoped views. The audit viewer shows only the rows the viewer's role grants (section 4). Security reviewers see security events; the owner sees all; agents see nothing. A view never changes the chain.

### 5.5 Field encryption and per-subject keys

- Personal fields in audit rows (for example a name in a sign-in event, or a purpose note that names a person) are encrypted with a per-subject key. The key is in the per-person key table (`04`), so erasure destroys the key (section 9).
- Non-personal fields stay in clear, so the chain can be verified after erasure without the keys.

### 5.5a One audit writer and verifier on Cdax.Tabula [PROPOSED, owner pending]

Docs section 81 and 85 (Tabula is the shared audit library) and DECISIONS-LOG lines 553 and 558 (consume extracted libraries) are DECIDED. This subsection states how the chain in 5.2 is stored; it changes none of 5.1 to 5.4 and none of the DECIDED text above.

- **One writer, one chain, one lock.** Every feature appends through `IAuditLog` / `ITransactionalAuditLog` (`Bazaar.Audit.Abstractions`) with its own operation kinds. No feature hashes rows or takes the append advisory lock itself. The Postgres writer lives in `Bazaar.Server.Audit.Postgres`; hashing and verification are `Cdax.Tabula` (`ChainHasher`, `ChainVerifier`) in `Bazaar.Audit.Abstractions`.
- **Format versions.** `audit_log` gains `hash_format smallint` (1 = pre-Tabula encoding, 2 = Tabula encoding on chain `bazaar.audit`) and `on_behalf_of text`. Existing rows are never rewritten; they stay format 1 and verify through a documented legacy verifier (`LegacyAuditChain`). New rows are format 2. A verifier reads each row's format, so a chain may mix formats; links (`prev_hash`) are continuous across the cut-over.
- **Merkle.** One implementation (Cdax.Kodo.Contracts `MerkleTree`); the encoding already used by signed checkpoints stays reproducible.
- **Per-run trails.** An in-memory, per-run trace (the developer sandbox) uses Tabula's `ChainHasher` on its own named chain and is not part of `audit_log`.
- **Guard.** An architecture test forbids new hash-chain implementations outside `Cdax.Tabula`, `Bazaar.Audit.Abstractions` and `Bazaar.Server.Audit.Postgres`.
- **Legal exposure:** none; storage mechanics only.

### 5.7 KEK custody events before the database is up [PROPOSED, owner pending]

The KEK must open before the database may start (the data-volume guard needs it), but a custody event (`kek.keyring.fallback`, `kek.keyfile.sealed`, `kek.keyring.required_unavailable`) is an audit entry and the audit log lives in the database. A sink that wrote straight to the audit log made the host's service graph circular and a production host with managed PostgreSQL could not start (found by `DataVolumeRefusalTests`, 2026-11-30).

Proposal (coordinator decision 2026-11-30, owner pending): the sink writes each event to a local append-only spool file (`<boot root or data root>/keys/kek-custody-spool.jsonl`) and forces it to disk before the open continues. If the spool write fails the open fails, so the rule of section 5 ("a failed record fails the open") holds. Once the audit log can be reached, a flusher copies the lines into it in order and removes them. Each line has a stable `spoolId`, also written into the audit payload: a crash between the audit write and the removal can repeat an entry (recognisable by its `spoolId`) but never lose or reorder one. A damaged line is written as `kek.custody_spool.unreadable_line` and never dropped. The spool holds event kinds and detail text only, never key material. The hash chain stays in Tabula (5.5a); the flush goes through the normal audit writer.

### 5.6 Anomaly alerts and auto-containment with undo

- Detections are deterministic rules first (for example a burst of reads on a personal object class, a read outside an agent's scope, a canary hit, an approval flood), and later optional model-assisted scoring. Each rule has a threshold, a window and a severity.
- Auto-containment actions are the kill-switch actions in `15` for one agent or one session: revoke leases, detach mount, block egress, pause sessions. Global containment (freeze writes) needs the owner's role.
- Every containment has an undo. The undo window is a setting with a floor. Undo restores the prior state and is itself audited. Undo of a containment that is still in force needs the owner's biometric check (section 8).
- Alerts go to the owner's devices and to security reviewers, through the notice channels in `15`.

**Undo as an owner action [PROPOSED, owner approved the plan 2026-12-09].** Undo of a containment that is still in force is one more owner-gated action on the shared owner payload (`32` section 5a), the same shape as merges and grant widening. Details are in `29` (Approvals, "Containment undo"). The server holds no standing biometric state: the assertion arrives with the undo request and is consumed by it.

**Host adapters [PROPOSED; the owner chose "adapt onto AgentSafety" on 2026-12-09].** `Bazaar.Server.AgentSafety` already holds the anomaly engine, automatic containment and the signed release for an agent stop. `Bazaar.Server.AuditAnomaly` therefore adds no second containment authority: the kill switch (`15`) stays the only place a stop is engaged or lifted, and the three ports are adapters in their own optional modules.
- **Kill switch** (`Bazaar.Server.AuditAnomaly.KillSwitch`, over `IAgentStop` and `KillSwitchEngine`). Agent scope: apply engages the agent stop with actor `system:anomaly`, which denies every effect, revokes leases and pauses the VMs; the action flags of a rule do not select parts of it (the agent stop is not partial, so any non-empty set engages all of it). Global scope: engage and resume of the global stop, owner only (already enforced by `ContainmentService`). Session scope: the kill switch has no session stop, so applying one is refused and recorded as a failed containment until a session stop exists (OPEN: the shipped draft rule `read-outside-scope` uses session scope, so it only alerts until then). Restore of an agent stop is the kill switch's own signed release (`ContainmentReleaseRequest`, doc 15): the undo request carries that release beside the owner payload and the biometric assertion of `29` (Containment undo), and the release is presented to the adapter for that request only.

- **Evaluation runs as a job** (`Bazaar.Server.AuditAnomaly.Jobs`, PROPOSED, no new owner choice). `audit-anomaly.evaluate` is a recurring Jobs entry whose handler calls `AnomalyEvaluator.EvaluateAsync` once per run and keeps nothing between runs beyond the evaluator's own window dedupe. The interval is the setting `Bazaar:AuditAnomaly:Jobs:IntervalSeconds` (default 60, floor 10; a lower or unreadable value uses the default). The module is optional and off by default like the other anomaly modules; with it off nothing evaluates. A run that fails (invalid settings, event source down) fails the job and the Jobs retry rules apply; it never engages containment on its own.
- **Agent scope** (`Bazaar.Server.AuditAnomaly.Scope`, PROPOSED). The roles of section 4 grant capabilities over GCs, modules and repositories, while an audited read names a table or object type, and no doc maps one to the other. Until the owner defines that mapping (OPEN), "in scope" is an operator list: `Bazaar:AuditAnomaly:Scope:AllowedObjectTypes` (comma-separated object types, a trailing `*` matches a prefix) with an optional per-principal list under `Bazaar:AuditAnomaly:Scope:Principals:<principal>`, which replaces the global list for that principal. **With no list configured every read counts as in scope**, so the `read-outside-scope` rule stays silent rather than flooding the owner; setting a list turns it on. The provider reads configuration only and never widens anything.
- **Event source** (`Bazaar.Server.AuditAnomaly.Postgres`, over the `audit_log` table the Tabula chain writes, read-only). Only `data.read` rows are mapped today (principal, session, object type, object id, result count, from the row payload of 5.1). `canary.hit` and `approval.requested` are not audit kinds yet, so they produce no events until a producer writes them.
- **Notices** (`Bazaar.Server.AuditAnomaly.Alerts`, over `IAlertPublisher`, doc 96). One alert per fired rule and principal: producer `audit-anomaly`, kind `audit-anomaly.<rule id>`, fingerprint over producer, rule and principal, identifiers only. Severity maps to a tier key by setting (default Low to `green`, Medium to `yellow`, High and Critical to `red`). The audience (owner devices, security reviewers) is the alert's owning role. Without the Alerts module the publisher is a no-op and the alert is still in the audit chain.
- All three are off by default with the module (`EnabledByDefault: false`) and fail closed when their dependency is missing.

Built status: BUILT-IN-PART. `Bazaar.Server.AuditAnomaly` has the rules, evaluator, containment and undo behind ports (`40`); the host adapters (kill switch, notice channels, event source, biometric) are not wired. The undo window is the time after a containment in which an undo is allowed; the owner may set it longer than the one-minute floor. The audit paragraph of `15` is updated to point here.

OPEN: the default threshold values, which are settings and start from safe drafts in the spike. Retention of raw read records is in section 9.

## 6. Disaster recovery

Update 2026-11-13: the whole-company export in doc 44 section 4.z uses this encrypted bundle format for transfer to a new install, and the restore wizard below restores it.

**Status: DECIDED.** Disaster recovery uses an encrypted recovery bundle, scheduled PostgreSQL backups, and a restore wizard. The same restore wizard is used for server migration.

Design consequences:

- The encrypted recovery bundle is a single sealed file. It holds: the configuration references (bootstrap values only, `03`), the sealed key-encryption-key export (`33` Q1 recommends a passphrase-sealed export for migration), the audit checkpoint head, the list of backup sets with checksums, the module list with versions and signatures, and the owner recovery material (section 7). The bundle is sealed with a key derived from a passphrase plus a hardware key or a sealed copy (section 7 quorum).
- PostgreSQL backups are scheduled: base backups plus WAL archive for point-in-time recovery, and a nightly `pg_dump -Fc` as a logical copy (`33`). The schedule, retention and offsite target are settings (`33` list).
- Restore drills run on a schedule (`backup.drill_interval_days`, `33`). A drill restores into a sandbox (section 2) and runs the checks in Kodo's self-test set.
- The restore wizard runs the same steps for disaster restore and for migration to a new host: verify bundle, restore keys, restore database to a point in time, restore Soul folders and Vault, rebuild indexes, verify audit chain from the last anchored checkpoint, start in read-only mode, then the owner confirms and writes are enabled. Every step is audited with the restore id.
- Migration uses the same wizard. The source host is set read-only, a final bundle is taken, and the target restores from it. The source is then retired or kept as a cold copy, by the owner's choice.
- The wizard supports a restore to a point before a known compromise, with the unrecoverable range recorded (`33` Q3, point-in-time recovery).

OPEN: KEK custody on Windows and the new-hardware path (`33` Conflict 1, DECISIONS-LOG follow-up). The bundle format is decided; the hardware-binding detail depends on that spike.

Cross-link: `33` (backup, DR and export; this doc decides the bundle and the wizard, `33` keeps the component table and the settings).

## 7. Owner recovery

**Status: DECIDED.** Owner recovery uses a recovery bundle, a backup-owner quorum, hardware keys, and delayed alerting for recovery.

Design consequences:

- The owner recovery bundle is the bundle in section 6, plus a recovery credential set. It is stored offline by the owner.
- Backup owners: the owner names a set of backup owners (n) and a threshold (k). Each backup owner holds a share and a hardware key. The shipped default is a threshold the owner sets during setup, with the wizard refusing k = 1 when n > 1 (a floor).
- Hardware keys are required for every quorum member. They are FIDO2 security keys, used with user verification. A passkey on a phone is not a quorum key.
- Starting recovery: a recovery is initiated by a quorum member. The initiation is audited and sends an alert to every existing owner device and every backup owner.
- Delayed alerting: recovery completes only after a time lock. During the lock, any existing owner device can cancel the recovery with biometric verification (section 8). The lock length is a setting with a floor (the shipped default is the longer, more protective option). Alerts repeat at intervals during the lock.
- Completion needs k shares or hardware key assertions, the time lock elapsed, and the owner's biometric check on the new device. Then the new owner device is enrolled, the old keys are revoked, and the event is audited with a signed proof.
- A recovery that is not cancelled is recorded in the audit chain before it completes, so the chain shows the recovery.

Built status: PARTIAL. Built in `Bazaar.Server.Components.Backup` (Recovery folder): `QuorumPolicy` (floors), `RecoveryCase` (time lock, cancel by owner device, distinct assertions), the FIDO2 assertion verifier, `ShamirSecretSharing` (k-of-n split and combine over GF(256), refuses a reused share, key check so k-1 shares fail) and `QuorumSettings` (settings section `Bazaar:Backup:OwnerRecovery`, shipped values equal the protective default). Section 7a (PROPOSED) covers share distribution, alerts, new-device enrolment and the optional bundle key (KDF id 2, off by default); those are built in `Bazaar.Server.OwnerRecovery` and the sealer. Not built: a revoker over the approval-key and credential stores, persistence of cases, the setup-wizard step that collects backup owners and their passphrases (the optional `OwnerRecoveryQuorumStep` collects only n, k, the time lock and the sealing flag as `backup.owner_recovery.*` settings; PROPOSED, doc 45 step 15d), and the setup wizard UI; the module reads those settings through `IQuorumSettingsSource` and the HTTP routes are built (section 7a).

### 7a. Owner recovery mechanics (PROPOSED, owner has not accepted)

**Status: PROPOSED.** Fills the places section 7 is silent on. Module: `Bazaar.Server.OwnerRecovery` (plus `.Abstractions`), optional, depends on the backup component. Nothing here changes a DECIDED line of section 7.

- **Share distribution.** At setup the server splits the quorum secret with Shamir k-of-n (the policy's k and n), seals one envelope per backup owner under that owner's own passphrase (PBKDF2-HMAC-SHA256 at the bundle KDF floor, AES-GCM, the owner id bound as associated data) and hands it over once through a delivery port. The server keeps no share and no secret afterwards; it keeps only the 32-byte key check, stored with the bundle header. There is no default delivery implementation.
- **Alerts.** Initiation publishes one top-tier ("red"), owner-role alert through the Alerts module (doc 96), fingerprint `backup.owner-recovery:<caseId>`, identifiers only. The "alerts repeat during the lock" rule is the Alerts reminder policy of that tier, so it is an operator setting and not a second scheduler. The alert resolves when the case is completed or cancelled. If no Alerts module is installed, or it refuses the publish, recovery does not start (fail closed).
- **New owner device.** After a completed recovery the old devices are revoked through an owner-device revoker port, then the existing ceremony (doc 32 section 5b) is used unchanged: the server issues a one-time console code for the owner human and the new device enrols with the code starter, with its attestation and biometric credential checks. Doc 32 section 5b already points a lost device at this path. With no revoker registered the step is refused. Not yet built: a revoker implementation over the approval-key and credential stores.
- **Bundle key.** Setting `Bazaar:Backup:OwnerRecovery:SealBundleWithQuorumKey`, off by default. When on, the bundle key is the passphrase key mixed (HMAC-SHA256) with the quorum secret under bundle KDF id 2, so opening the bundle needs the passphrase and k shares. Turning it on before shares are distributed makes the bundle unopenable, so setup must distribute first.

- **Settings bridge.** `IQuorumSettingsSource` returns the quorum values: from the registry settings `backup.owner_recovery.*` through `ISettingStore` (a key that cannot be read keeps its shipped value and is logged by name only), or from the configuration section when no settings store is registered. The policy in force is the saved quorum (`IRecoveryMemberStore.GetQuorumAsync`), else the source, else `QuorumPolicy.Default`; the floors always apply through `QuorumPolicy.Create`.
- **Owner setup routes (PROPOSED).** Both take the owner bearer token, the device's signed approval and its biometric assertion (high risk), like cancel, with a payload built from the token and the request; they answer 503 without the verifiers. `POST /owner-recovery/members` (action `owner_recovery.member`, args hash over member id, credential id and COSE key) registers a backup owner's FIDO2 hardware key: idempotent for the same member and key, 409 when another member holds the credential id, refused while a case is open. Registering from a pasted credential is the interim path; registration over a WebAuthn ceremony is a later step. `POST /owner-recovery/setup` (action `owner_recovery.setup`, args hash over the member ids, never the passphrases) takes exactly n already registered members with their passphrases (12 to 256 characters), refuses with 409 while a case is open, saves the quorum, splits a fresh 32-byte secret and returns each sealed envelope once (base64, `Cache-Control: no-store`) with the policy and the key check (hex). The secret is zeroed afterwards; secret, shares and passphrases are never logged, stored or echoed.

OPEN: the default k and n values and the default time lock. These are settings; the shipped defaults are proposed in the spike. The owner has not chosen numbers. Needs counsel for the recovery of a company account in a multi-human company.

## 8. Biometrics and multi-factor

**Status: DECIDED.** Full multi-factor sign-in uses biometrics: 3D face with LiDAR, multi-lens or zoom face capture with liveness, voice, and fingerprint, alongside hardware keys. Biometric templates stay on the device and never reach the server. Biometric verification is required for sign-in, recovery and high-risk actions.

Design consequences:

- Templates are enrolled on the device, in the device's secure hardware, and never leave it. The server stores no template, no template hash and no face image.
- The device produces a signed assertion: device key, the factor used (face with depth, face with multi-lens or zoom, voice, fingerprint, hardware key), the liveness result, and the time. The server verifies the signature against the enrolled device key (`32` section 5a) and the freshness of the challenge.
- Liveness is provided by the device or the platform API. Where a platform offers no liveness, the factor is not used for high-risk actions. Face with depth from LiDAR is the strongest factor; multi-lens or zoom is accepted only with a liveness check the platform reports as passed.
- Passkeys (WebAuthn) remain the transport for sign-in (`32` section 4). A passkey assertion with user verification plus the device biometric assertion together form the sign-in. Passkeys stay owner-held and never enter the Passport (`14`).
- Required for: sign-in on a new device, every recovery step (section 7), every high-risk action (role change, grant widening, export of all data, retention or legal-hold change, module permission approval, containment undo, erasure of another person's data, and any Tier 2 approval in `15`).
- Android uses the platform biometric prompt per approval (`29`). Windows uses the device face or fingerprint through the platform. Each platform provider sits behind an interface (`03`).
- Biometric data is never in logs, the audit chain or backups.
- A device without a required factor cannot perform a high-risk action. It can still read.

Built status: PLANNED (format PROPOSED in 8.1; software verifier built in `Bazaar.Server.Biometric`, spike S-BIO B1 passed, B2 and B3 need the owner's devices; record in `docs/spikes/S-BIO.md`). Spike per platform (LiDAR face on the owner's device, multi-lens fallback, liveness reporting, fingerprint).

OPEN: the platform list for LiDAR face beyond the owner's devices and the exact liveness reporting per platform. These are device-capability questions for the spike, not policy choices. The biometric matching thresholds stay with the platform.

### 8.1 Biometric assertion format [PROPOSED]

**Status: PROPOSED (coordinator request 2026-11-20; not an owner decision).** Section 8 says the device produces a signed assertion and the server verifies it, but names no wire format. This section fixes one, built on WebAuthn assertions, and says plainly what a server can and cannot learn from one. It stays PROPOSED until spike S-BIO (below) passes on the owner's hardware.

**What a server can know.** WebAuthn gives the server three things it can check: the credential was made by an authenticator of a known kind (attestation), the authenticator signed this exact challenge, and it reports a user-verified flag (UV). UV is not "biometric": a PIN sets it too. The factor (face with depth, face with multi-lens, voice, fingerprint) and the liveness result are claims the device makes. They carry weight only because the credential's attestation shows a genuine platform authenticator, and because the claim is inside the signed data. The server therefore trusts the attested platform for factor and liveness, and treats a claim from an unattested credential as no claim.

**The assertion (`BiometricAssertion`, version 1).** One JSON object through `IWireCodec`:

| Field | Meaning |
|---|---|
| `v` | `1`. Any other value is refused. |
| `credential_id` | The WebAuthn credential the device signed with (base64url). |
| `authenticator_data` | Raw authenticator data (base64url): rpIdHash, flags, sign count. |
| `client_data_json` | The UTF-8 client data (base64url), `type` `webauthn.get`. |
| `signature` | The ES256 signature over `authenticator_data` followed by SHA-256 of `client_data_json` (base64url). |

The client data carries three Bazaar members inside the signed bytes: `bazaar.factor` (`face-depth`, `face-multi`, `voice`, `fingerprint` or `hardware-key`), `bazaar.liveness` (`passed` or `not-reported`) and `bazaar.at` (milliseconds since the Unix epoch). The `origin` is `bazaar-device:<device id>`, since a native client has no web origin.

**Binding to the action.** The challenge is `SHA-256("bazaar.biometric.v1" 0x00 SHA-256(owner payload bytes))`, where the owner payload bytes are `OwnerSignedPayload.Build` of the action being approved (section 7 and doc 32 section 5a). The assertion therefore covers the same action id, args hash, human, device, expiry and single-use nonce as the owner signature, and cannot be replayed for another action. The two signatures travel together; neither works alone.

**Server checks, in order, each fail-closed with a fixed reason code and no detail about key material.**
1. `v` is 1 and every field is present and within size limits.
2. The credential is registered to the deciding human and device, and is single-device (WebAuthn backup-eligible and backup-state flags are both clear). A synced passkey is refused.
3. `rpIdHash` matches the instance's relying party id; user presence and user verification flags are set.
4. Client data `type` is `webauthn.get`, `origin` is the device's own, and `challenge` equals the challenge above.
5. The signature verifies under the stored credential public key (ES256).
6. The sign count is strictly greater than the stored one (a stored zero accepts the first), or a clone is suspected and the credential is refused until the owner re-enrols.
7. `bazaar.at` is within the clock-skew bound of server time (the same bound as `OwnerSignatureOptions`).
8. The credential's attested properties, recorded at enrolment, allow the claimed factor, and the factor is in the action class's allowed list (setting `biometric.allowed_factors.<class>`; the shipped default for high-risk actions is face with depth, face with multi-lens, and fingerprint). For every factor used on a high-risk action `bazaar.liveness` must be `passed`. This is a floor, not a setting, and it restates section 8: where a platform reports no liveness, the factor is not used for high-risk actions.

**Enrolment.** The device registers a platform credential with attestation at the same moment it enrols its owner-approval key (doc 32 section 5a, whose enrolment path is still OPEN). The server verifies the attestation chain once and stores the credential id, the public key, the attested properties (hardware-backed, user-verification required, authenticator type) and the sign count. Android uses key attestation with the Keystore key set to require biometric (BIOMETRIC_STRONG) authentication on every use. Windows uses the platform authenticator with Windows Hello. The full ceremony (who may start it, the enrolment challenge that ties the credential to the approval key, attestation roots, one transaction with the audit row) is doc 32 section 5b [PROPOSED].

**Where it plugs in.** `IWideningBiometricCheck` (doc 48 section 4) and the owner-gated actions in section 9 call one `IBiometricAssertionVerifier`. It lives in its own module, `Bazaar.Server.Biometric` with `Bazaar.Server.Biometric.Abstractions`, and keeps the WebAuthn parsing in one namespace so the backup-owner verifier (`Fido2AssertionVerifier`, section 7) and the passkey sign-in module can move onto it later instead of keeping separate copies. Templates never reach the server (section 8), and the assertion holds none.

**Spike S-BIO (pass criteria fixed here, before any run).**
- B1 (software, runs in CI): a software ES256 authenticator produces assertions in this format. The verifier accepts a correct one and refuses each of: wrong version, wrong challenge (another action), wrong origin, wrong rpIdHash, UP or UV clear, backup flags set, bad signature, replayed or lower sign count, stale `bazaar.at`, unattested or disallowed factor, liveness not passed on a high-risk action, unknown credential, and oversized or truncated input. Hostile input never throws.
- B2 (hardware, owner's devices): an Android Keystore key that requires BIOMETRIC_STRONG on every use signs the challenge, the key attestation chain verifies, and the attested properties show per-use biometric. A Windows Hello credential signs and the platform reports whether the factor was biometric or PIN.
- B3 (hardware, the owner's LiDAR device and the multi-lens fallback): the platform reports the factor and the liveness result in a form the client can place in `bazaar.factor` and `bazaar.liveness`.
Fail consequence: if B2 cannot tell biometric from PIN on a platform, that platform cannot perform high-risk actions and stays read-only for them (section 8). If B3 fails, the factor is dropped from the allowed list.

OPEN: whether Windows Hello can report biometric versus PIN (B2). If not, the Windows head cannot satisfy section 8 for high-risk actions and the owner decides between PIN-accepted and Android-only approvals.


## 9. Retention

**Status: DECIDED.** Retention periods are set by the owner per data category. Deletion is soft first. Legal hold blocks removal. Crypto-erase destroys per-subject keys and produces a signed proof of erasure.

Design consequences:

- Retention is a per-category table: category, period, soft-delete window, hold behaviour, and erasure method. The categories are the same as the data inventory in `32` section 9. Periods are settings. The GC log is never purged (`01`); its personal fields are removed only by crypto-erase.
- Soft delete: a delete marks a row with a tombstone and hides it from normal views. Restore is possible within the soft-delete window. Soft delete is recorded in the audit chain.
- Legal hold: a hold names a scope (a person, a GC, a company, a category) and a reason. While a hold is active, purge and crypto-erase in its scope are blocked. An erasure request inside a hold is queued, not refused, and the subject is told the hold status where the law requires it (needs counsel). Holds are visible to the owner and audited. Creating or releasing a hold requires the owner's device-key signature (doc 15), verified through the shared `IOwnerSignatureVerifier` with action `legal_hold.create` or `legal_hold.release` (owner card, 2026-11-16). Biometrics are layered on when they ship (section 8).
- Crypto-erase: destroy the per-subject key (`04`, `15` C01) and append a tombstone. The GC structure, timestamps and authorship stay (C01). The erasure proof is a signed document with: subject reference (a salted hash, not the name), the key ids destroyed, the scopes covered, the backup expiry date after which the data is unrecoverable from backups, the time and the signing key. The proof is stored in the audit chain.
- Backups keep old keys until the backup expires. The backup retention is the erasure window (`33`, C01). The proof states the window date.
- Raw audit read records (section 5) have their own retention period, a setting. Their personal fields are crypto-erasable like any other.
- Retention changes are high-risk actions (section 8).
- Sweeper (built, `Bazaar.Server.Retention`): an hourly job asks each module's retention store for records past their period, soft-deletes them, then purges them after the soft-delete window. A hold covers a record when its scope is the record's person, GC or category, or the whole company; holds are re-read before every batch, a hold that cannot be read stops the sweep, and an unrecognised scope kind is treated as covering everything. Crypto-erase is not part of the sweep.

Built status: PARTLY BUILT. Legal hold create and release are built in `Bazaar.Erasure` (`ILegalHoldAdmin`, `LegalHoldService`): the owner's signature is checked through `IOwnerSignatureVerifier`, the signature binds the exact scope and reason (or the hold id), the signing device id is stored on the event, and the append-only event and its audit row commit in one transaction. Racing releases of one hold append one event. Biometrics layer on when they ship. Retention periods, soft delete and crypto-erase proofs are tracked in their own work.

PROPOSED (owner chose this option on a decision card, 2026-12-09; pending the owner's typed confirmation): the proof signer contract is asynchronous and key-version pinned. The erasure path asks the Identity Service for the live signing key version first (`KeyId` names key and version), then signs the proof bytes with exactly that version, so the key id that is part of the signed bytes can never differ from the key that signed. A rotation between the two steps makes the sign call fail closed and the erasure retries with the new version. Verification stays a pure check against the public key for the named version. Where signer, subject-reference salt, backup window and the transactional audit log are all composed, the proof is required and a failure rolls the key destruction back; with any piece missing the erasure runs as before and the report names the missing piece.

OPEN: erasure inside Vault history and git history (`33` Q6, C38). The owner has not decided this, and the options are encrypted personal notes or history rewrite. Needs counsel. The shipped default for Vault pages is the most protective option (no personal data in a Vault page without per-subject encryption), still to be designed in `18`.

OPEN: whether key destruction counts as erasure under each jurisdiction (C01 (c)). Needs counsel.

## 10. Secrets

**Status: DECIDED.** Secrets live in a server vault. Agents get scoped, short-lived tokens. Each agent has its own identity. Secrets are rotated, and any token can be revoked at once. The server injects secrets. A Passport may be mounted per agent, scoped to that agent only, as the owner chose.

Design consequences:

- The vault is `ISecretStore` (`14`, C05). Only bootstrap values (the key-encryption-key reference and the database credential, `03`) live outside it.
- Agents never see provider keys or App keys. They get leases from `ICredentialBroker` (`15`): a GitHub App token narrowed to one repository, or an injected cookie at the proxy. Lease lifetime is short (minutes, a setting with a floor on the upper bound).
- Per-agent identities: each agent has its own identity record, its own GitHub App installation scope where the platform allows, its own mount and OS account (`15`), and its own leases. No agent shares a credential with another agent.
- Server injection: the server writes a secret into the destination (proxy, broker call, a single browser session, or a host-side git push, `14` C05). Secrets never enter a VM environment variable or a VM disk.
- Rotation: scheduled rotation for each secret class (a setting per class), and on demand. Rotation of a key re-wraps DEKs and does not re-encrypt rows (`14`). Rotation of a provider or App key is audited and checked by a test call before the old key is retired.
- Instant revoke: revoking a lease, an agent identity, a secret or a device takes effect at the next broker call. The kill switch (`15`) revokes all of an agent's leases in one step. The revocation is audited.
- Mounted Passport, per agent: the owner chose to allow a Passport mount scoped to one agent. The security note advised against it (`14`). The mount holds metadata and a session-cookie profile only (`14` C02), is read-only, is on its own share and OS account, carries canary credentials, and detaches on hard taint (`15`). The shipped default for new installs is off, and the operator enables it per agent. This is a shipped default, not a loosening of the owner's decision.
- The owner-class credentials (owner merge credential, `14`) are never leased to an agent.

OPEN: the default lease lifetime and the rotation schedule per class. These are settings. Token lifetime for GitHub App tokens is still unverified (`21` test T4).

Credential broker settings (the module `Bazaar.Server.CredentialBroker`; configuration section `Bazaar:CredentialBroker`). The values below are shipped defaults of the OPEN item above, not decisions. The floor on the upper bound is part of the DECIDED rule: a setting may only tighten it. A value above the floor is clamped to it and the clamp is audited (`credential.broker.setting_clamped`).

| Setting | Shipped default | Floor or range | Meaning |
|---|---|---|---|
| `Bazaar:CredentialBroker:DefaultLeaseMinutes` | 5 | 1 up to the effective maximum | Lease lifetime when the request names none. |
| `Bazaar:CredentialBroker:MaxLeaseMinutes` | 15 | 1 up to 60 (the shipped ceiling) | Upper bound. A request with a longer ttl is refused with a typed reason (`TtlAboveCeiling`), never clamped. |
| `Bazaar:CredentialBroker:Rotation:<class>:IntervalHours` | 720 | 1 up to 8760 | Scheduled rotation interval for one secret class (for example `provider-key`, `app-key`, `kek`). On-demand rotation is always available. |

Behaviour of the broker in short: a lease is for one agent; a GitHub lease names exactly one bare repository and explicit permissions no wider than the agent's grant; the owner-class credential is never leased; every call re-checks the kill switch and revocation first, so a revoke (by lease, agent, secret or globally) takes effect at the next call; a rotation re-wraps, test-calls the new key and only then retires the old one (a failed test call keeps the old key and is audited); with no database the broker is an unavailable stand-in that refuses and reports degraded health. Every issue, refusal, revoke and rotation step is audited.

**Credential broker: grants, durable stores and rotation classes [PROPOSED, owner sign-off pending; no new owner choice, this fills the gaps the built module left].**

- **Agent id type.** Doc 15's sketch writes `ICredentialBroker.LeaseAsync(AgentId a, string service, string purpose, TimeSpan ttl)`. The built broker uses the string agent id that Identity (`ICredentialLeaseStore`, `IGitHubAppTokenPort`) already uses, and takes one request record (agent, service, purpose, ttl, credential kind, one bare repository, explicit permissions) instead of loose arguments, because a GitHub lease must name one repository and its permissions. The doc 15 line is a sketch; this is the contract.
- **Who owns grants.** A grant says what one agent may be leased for one service (credential kind, installation, the bare repositories, the widest permissions). Grants are the owner's decision, so they are written only through an owner-approved action (capability class `grant-scope`, doc 15) and never by an agent or by a module on its own. Storage is the broker's own Postgres provider (`Bazaar.Server.CredentialBroker.Postgres`, table `broker_agent_grant`, migration namespace `credential_broker`). With no grant a lease is refused, and an owner-class credential is refused whatever a row says.
- **Durable revocation.** One lease or one secret is revoked by a row in `broker_revocation` (lease or credential id, revoked_at, reason). Every broker call reads it. With no database the store throws and the broker refuses. Rows are never deleted.
- **Rotation state.** `broker_rotation_state` holds the last successful rotation per secret class so the schedule survives a restart.
- **Rotation classes.** Each rotatable class is a plug-in of the broker (`IRotatableSecretClass`) that lives in `Bazaar.Server.CredentialBroker.Rotation`: `secret-scope-key` (re-wraps the data keys of `ISecretStore` scopes under a new key; rows are not re-encrypted; the test call decrypts one record per scope under the new wrap before the old wrap is retired) and `github-app-key` (mints the new App key, the test call mints and discards an installation token with it, only then is the old key retired). A class whose collaborator is not configured is not registered, so it is never offered.

**Credential broker: grant route, host seams, staged candidates, manual App key upload [PROPOSED, owner sign-off pending; no new owner choice].**

- **Grant route.** The grant writer (`IAgentGrantAdmin`) is reached only through an owner-approved action: a grant request files an owner approval (`grant-scope`, doc 15) naming agent, service, credential kind, installation, repositories and permissions; the approval id is verified against the approvals store (signed by an enrolled owner device, not expired, not already used, arguments hash equal to the grant asked for) before the row is written, and an approval backs at most one grant. Revoking a grant needs no approval (it only narrows) but is audited. No agent and no module can call the route.
- **Host seams.** `IScopeKekRotationTarget`, `IScopeSecretSampleSource`, `IGitHubAppRotationRoster` and `IKekKeyedRewrapStore` are implemented by the host-side Postgres provider of the rotation module over the existing secret store, KEK provider and Identity key store. A class is offered only when all of its seams are present.
- **Staged candidates are durable.** A candidate that is staged but not yet activated is recorded in Postgres (`broker_rotation_candidate`: class, candidate id, state `staged`, `testing`, `activated` or `discarded`, no secret value) so a restart finishes or rolls back the rotation instead of forgetting it. A candidate key itself is held only where its class already keeps keys (the secret store for App keys, the KEK provider for scope keys).
- **GitHub App key: manual upload.** GitHub has no documented API to create an App private key, so `IGitHubAppKeyIssuer` is a manual-upload issuer: the owner generates the new key on GitHub and pastes it through an owner approval card in a client; the server validates the PEM (`GitHubAppKeyValidation`), stores it as the staged candidate in the secret store, and the normal test call and retire steps follow. The pasted value never enters an audit entry, a log or a card after submission. Until an owner uploads a key for a rotation, the class reports the rotation as waiting for upload, and the old key stays active.

Built shape of those seams (still PROPOSED; module `Bazaar.Server.CredentialBroker.Rotation.Postgres`, configuration section `Bazaar:CredentialBroker:Rotation`, every seam off until its setting is present, so a host that sets nothing offers no class):

- **Scope key class.** `secret-scope-key:CandidateKekProvider` (`file`, `dpapi` or `tpm`) turns on `IScopeKekRotationTarget` and `IScopeKekProviderSource`. A KEK id is fixed per provider kind (`file-kek-v1`, `dpapi-kek-v1`, `tpm-kek-v1`), so a rotation moves the scope keys to a new key file of a different kind; a kind whose key file already exists is refused (a retired key is not reused), and `openbao` is not offered. While a candidate is staged the secret store runs over a router that wraps under the active KEK and opens wraps under both KEKs. Only the secret store's scope keys move; the host KEK that the other stores use is untouched, so after an activation the host's `Bazaar:Identity:KekProvider` still names the old kind and the router reads the activated kind from `broker_rotation_candidate` at start. The old key file is left for the operator to remove.
- **Staged candidates.** `broker_rotation_candidate` (class, candidate id, state, a secret-free detail, timestamps) is written before the first wrap moves. At host start, and at the start of the next run, a class finishes an open candidate (re-wrap resumed, test call passed, activated) or rolls it back; one that cannot be reopened stays recorded and is reported. With no database the log is a fail-closed stand-in and no rotation starts.
- **App key class.** `github-app-key:TestInstallationId` and `TestRepository` (and optional `TestPermissions:<name>`, default `metadata=read`) turn on the roster, the manual-upload issuer and its owner-only routes under `/api/broker/v1/rotation/github-app-key` (`POST .../{agentId}` with `{"privateKeyPem": "..."}`, `GET .../pending`). The staged key is the secret `github-app.candidate.<agent>` in the installation scope. A run with no uploaded key ends as `WaitingForUpload`; it does not record a rotation time and the scheduler asks again at its next tick. After a retire the old key is for the owner to delete in the App settings on GitHub: the issuer cannot revoke at GitHub.

**Credential broker: lease-kind registry [PROPOSED, owner sign-off pending; no new owner choice, it is the prerequisite that doc 97 names for any new credential kind].**

- **Why.** `BrokerLeaseKind` is a closed enum (`GitHubRepositoryToken`, `InjectedCookie`) and `CredentialBroker` branches on it in four places (request checks, grant check, mint, and the scope-prefix decode in `CheckAsync`). A new kind cannot be added from outside the broker module.
- **Shape.** A kind is identified by a lowercase id string (`BrokerLeaseKind` becomes a value type over that id, with the two built kinds as named constants, so call sites that name them keep compiling). Each kind is served by one `IBrokerLeaseKindHandler` (in `Bazaar.Server.CredentialBroker.Abstractions`) with: the kind id; the scope prefix its leases carry (decoded back to a kind and target in `CheckAsync`); `ValidateRequest` (kind-specific shape rules, for example the one-bare-repository rule); `ValidateAgainstGrant`; and `MintAsync` (returns the target, an optional secret value and an expiry cap). The two built kinds move behind handlers with no change in behaviour; their tests pass unchanged. The checks that apply to every kind stay in the broker: kill switch, quarantine and taint, ttl ceiling, owner-class refusal, grant exists, account exists, revocation, audit first, lease store.
- **Registration.** Handlers come from the host's service collection. A request for a kind with no handler is refused with `Unavailable` and a fixed detail; two handlers for one id is a start-up error. A handler is optional: a host with only the built kinds behaves as today.
- **Grant shape.** A kind that needs more than installation, repositories and permissions (doc 97: audience, resource and scopes) keeps those in its own grant detail table owned by its module, joined to `broker_agent_grant` by grant id. The base row and the owner-approved `grant-scope` route are unchanged; the approval's arguments hash covers the extra detail. Built (2026-12-09, code only): the route carries an optional `detail` (kind name plus JSON object) and reaches the module through the neutral seam `IGrantDetailWriter` in `Bazaar.Server.CredentialBroker.Grants`; the canonical detail is in the hash; the base grant is written first (`IAgentGrantAdmin.GrantAsync` now returns the grant id), then the detail, and a failed detail write retires the base grant (compensation, audited, approval stays consumed). With no writer installed for the kind the route answers 422 `detail_unsupported`.
- **Built status (2026-12-09, code only, the item stays PROPOSED).** `BrokerLeaseKind` is a `readonly record struct` over the id string; the audit `kind` text is the id, so the two built ids stay `GitHubRepositoryToken` and `InjectedCookie` (not lowercase) to keep audit entries unchanged. `IBrokerLeaseKindHandler` lives in `Bazaar.Server.CredentialBroker.Abstractions` (API version 2.1.0: 2.0.0 for the enum to struct change, which is breaking, then the additive default method `ValidateAgainstGrantAsync`, which the broker calls so a kind may read its grant detail without a blocking wait). Overlapping scope prefixes are also a start-up error.


## 11. AI agent safety

**Status: DECIDED.** Agents operate under permissions, token budgets, a kill switch, approval gates, dry runs in a sandbox copy, and replayable runs. Untrusted input taints a session, and high-impact actions then need owner approval (`15`).

Design consequences:

- Permissions: each agent has a permission set (capability classes, scopes and models, `15` and `14`), enforced by the `ToolDispatcher`. The prompt never carries authority.
- Token budgets are quotas. Each agent has a token quota per window (hour, day, week), set in the settings registry. Breach denies the call and is shown on the agent's chip. Quotas are not money budgets (K5).
- Cost is shown in the observatory and the usage views (`23`). Cost never stops work by itself. A spend ceiling that halts work is REJECTED under the Resource Economy decision. See OPEN 11.2.
- Kill switch: per agent and global (`15`). A global kill freezes egress and write tools; the status page stays up. Triggers are the host CLI, the automatic breach rules (section 5.6), and the owner's devices. The kill switch is tested in a weekly drill.
- Approval gates: the tiers in `15`. The owner's approval uses the signed approval flow with the biometric check for high-impact actions (section 8).
- Taint: external content taints hard, agent text softly (`15`). Once a session is hard-tainted, high-impact actions need owner approval per action, and the session is not trusted again. Tainted sessions are replaced by a fresh session seeded with an approved summary (`15`).
- Dry run in a sandbox copy: any change to a Vault page set, a Kanban plan or a code branch can be dry-run in a sandbox copy of the company (section 2). The dry run has blocked egress, fake credentials and an audit stream. The dry-run result is shown to the owner before the real run.
- Replayable runs: each turn stores its inputs, tool calls, tool results and model responses, with secret values replaced by references. A run can be replayed against recorded tool results with no external effect, to debug or to show the owner what happened. Replay is audited.
- Loop-guard trips go to the Psych Ward (`26`, C34).

OPEN 11.1: the default token quota values per agent class. These are settings with drafts in `09`/`05`.

DECIDED 11.2 (owner, 2026-11-13, card answer): token and quota budgets only. No money budgets and no money cap that stops work. Cost is shown as display and analysis only, and never gates an agent.


Built status, enforcement point (PROPOSED, 2026-12-10): the quota is checked before every step of an agent turn and before every wake, and a model call's tokens are booked after it; see doc 06 "Quota and spend limits still apply". The code behind 11.3 and 11.4 below is not what main has: `ITokenBudgetService`, `ITokenBudgetStore`, `TokenBudgetOptions` and the `agent_token_spend` table (migration `agent_safety/0001`, a `bigint` column) all count in 64-bit integers, there is no `TokenAmount` type, and no `agent_safety` migration after 0002 is a budget migration (0005 is auto-containment, 0006 the drill result, there is no 0007). The enforcement point above works on that 64-bit path. Whether the 11.3 and 11.4 text is to be rebuilt or withdrawn is an owner question.

DECIDED 11.3 (owner, 2026-11-19, project chat): agent token budget amounts are exact numbers of any size, and they never wrap. A chaos test reported a spend of the largest 64-bit value, the window sum wrapped negative, and the call was admitted. The owner chose to support any size instead of capping: "Or we can over engineer and support millions of digits, decimals, and a number so astronomically large that it's honestly inappropriate. Because we love over engineering... The only concern is how we store that in postgres." The rules:

- One value type, `TokenAmount` in `Bazaar.Contracts`, carries every agent token budget amount: a spend, a limit, a window sum, and the remaining count in a decision. It is an arbitrary-size integer with a decimal scale, so it is exact and can hold fractions. It is never negative, NaN or infinite, and it never wraps. The type has no maximum of its own. No binary floating point is used anywhere on this path.
- Size limits are a separate policy value, `TokenAmountBounds` (digits allowed before and after the point). Parsing, JSON reading and bounded addition take a bound. This slice uses `TokenAmountBounds.PostgresNumeric` everywhere: the PostgreSQL `numeric` limits of 131,072 digits before the decimal point and 16,383 after. A value outside the bound is refused. A sum outside it is not representable, and the budget treats it as over every limit, so the call is denied. Nothing saturates silently.
- Fast path: a spend with more integer digits than a window's limit can never fit. It is denied as never fitting before anything is summed, so a hostile amount costs only a digit-count comparison.
- Text form: ASCII digits, an optional fraction after one `.`, and an optional exponent (`e`, an optional sign, digits). No sign, spaces, separators, NaN or infinity. Length and exponent are checked before any big-number work, so hostile input cannot slow a budget check.
- JSON: written as a string holding the canonical decimal. Read from a string or a raw number token, never through `double`.
- Postgres: this slice stores amounts inline. `agent_token_spend.tokens` becomes unconstrained `numeric` and keeps `CHECK (tokens > 0)` (migration `agent_safety/0005`). The store sends amounts as text cast to `numeric` and reads them, and their sums, as text, because the driver's `decimal` and `BigInteger` mappings cannot carry every scale. An amount outside the `numeric` limits is not stored inline. Since 11.4 was built it goes to the large tier when the limits allow it; it is never truncated. A sum that overflows `numeric` in SQL is redone by the streamed adder of 11.4; a sum that still cannot be compared denies the call. It never surfaces as an allow.
- Unchanged: a zero spend is checked and not recorded; the per-agent lock and the atomic check-and-record stay as they are. Each window limit is a setting and must be greater than zero.

Scope of 11.3 now: agent token budgets only (spends, limits, sums, decisions and the `agent_token_spend` table), stored inline as `numeric`.

The larger tier for amounts beyond the `numeric` limits is specified in 11.4. The separate bounds policy is what lets it be added without changing `TokenAmount`.

Built status, gateway counters: BUILT (2026-11-19). The `gw_usage` token columns are `numeric` (migration `gateway/0001`), and `GatewayTokenUsage`, the usage accumulator, totals and hourly rollup use `TokenAmount` (docs `05` and `23`). An upstream usage value that is negative, not a number, or outside the `numeric` bounds is not stored: the report is ignored and the row uses the estimate, marked estimated. The large tier of 11.4 does not apply to these counters yet.

DECIDED 11.4 (owner, 2026-11-19, project chat and card): the disk is the limit. The owner's words: "why not. Make the disk the limit. Just make sure it still stays secure and encrypted in postgres properly and won't be a seperate database we use." On the card that followed, the owner chose no field encryption for amounts. Built status: the storage tier is BUILT (2026-11-19: migration `agent_safety/0006`, the chunk codec in `Bazaar.Contracts`, the store and sweeper in `Bazaar.Server.AgentSafety`); the digit-stream intake and limits as large amounts are BUILT (2026-11-19: migration `agent_safety/0007`, the stream writer in `Bazaar.Contracts`, the intake route and the large limit path in `Bazaar.Server.AgentSafety`); the audit entry for setting changes and the Kodo self-check hook are not built. The rules:

- No amount is clamped, wrapped or replaced by null because of its size. The only ceilings are storage and the operator's intake guard below.
- Same database. Large amounts live in the main Postgres database, in the `agent_safety` namespace. There is no second store, no file on the data root and no external service. Backups (`33`) and restores therefore cover them with no extra step.
- No field encryption (owner card, 2026-11-19). Token amounts are not personal data, so they stay in clear like every other non-personal field (section 5.5). They are protected by the database role grants and by the operator's disk encryption. If an amount ever becomes attributable personal data, section 5.5 applies and this item is reopened.
- Two tiers, one representation per value. An amount that fits the `numeric` limits is always stored inline (11.3). Only an amount that does not fit is stored in the large tier. A result of arithmetic that fits again is written inline.
- Large tier layout. `token_amount_large (id, integer_digits bigint, fraction_digits bigint, sha256, state, created_at)` holds the header. The digit counts and the hash may be NULL while `state` is `writing`, and a CHECK requires them once the amount is sealed. `token_amount_large_chunk (amount_id, part, seq, digits bytea)` holds the digits. Digits are packed two per byte (base 100), aligned at the decimal point: the integer part is padded with one leading zero digit when its length is odd, and the fraction with one trailing zero digit. `part` is 0 for the integer part and 1 for the fraction. Integer chunks are numbered from the decimal point outward, and fraction chunks from the decimal point onward. Every chunk holds exactly 1 MiB of bytes (2,097,152 digits) except the outermost one. The chunk size is fixed; it is a layout choice, not a setting.
- `agent_token_spend` gets `tokens_large` (a reference to the header). Exactly one of `tokens` and `tokens_large` is set, enforced by a CHECK.
- Streamed arithmetic. Comparison reads the two headers first: the amount with more integer digits is larger, with no chunk read. Otherwise it walks the chunks from the most significant end and stops at the first difference. Addition and subtraction walk from the least significant end with a carry and write a new amount. Memory use is one chunk per operand, so RAM does not bound an amount. A single `bytea` field (1 GB) does not bound it either. The digit counts are `bigint`, which allows about 9.2 x 10^18 digits per amount; no disk holds that.
- Integrity. `sha256` covers the packed digits from the least significant end: fraction chunks from the outermost inward, then integer chunks from the decimal point outward. It is checked when an amount is read in full, and by the Kodo checksum self-check (`46` section 17.2). A mismatch is a data integrity finding: the budget logs it and denies.
- Writing. A large amount is staged (`state = writing`) in its own transactions, one per batch of chunks, then sealed. Staging uses a second pooled connection while the per-agent lock is held. The spend row that refers to it is inserted in the same transaction that seals it. A staged amount that is never sealed is removed by a sweeper job after `agent.budget.large_amount_staging_hours`. A large amount is deleted with the spend row that owns it, by the existing window prune.
- Budget checks stay bounded by the limit, not by the spend. A spend with more integer digits than the window limit is denied from its digit count alone (11.3 fast path). A denied spend is never stored. So large rows exist only when the operator has set a limit that large, and a hostile amount costs one header comparison.
- Window sums. Inline rows are summed in SQL as today. Large rows in the window are added by the streamed adder. If any large row is in the window, the streamed comparer checks the running sum against the largest limit and stops as soon as it is exceeded; the retry time for such a window is reported as unknown (the maximum). Otherwise the final sum is materialised and decided by the same evaluator as inline sums. A final sum that does not fit `agent.budget.in_memory_max_digits` denies.
- Intake guard. `agent.budget.amount_intake_max_digits` bounds how many digits an amount may have when it enters the server (wire, HTTP, upstream usage report, configuration). Text longer than the guard is refused before it is scanned, with a clear error. It is never truncated. The default is the inline tier (131,072 digits before the point and 16,383 after). The operator may lower it, or raise it up to "unlimited". Raising it is an audited change.
- Transport above the frame size. A wire frame holds at most 262,144 bytes (`02`), so an amount with more digits than a frame can carry arrives as a digit stream on the HTTP blob channel and is staged chunk by chunk. BUILT as `POST /blobs/token-amounts`:
  - Access: the same bearer authentication, transport rule and HTTP rate bucket as the blob upload, and the owner principal only, since only the operator changes the `agent.budget` settings. Another principal gets 403.
  - Body: the plain text form only, ASCII digits with an optional `.` and more digits. The stream form takes no exponent, sign, space or line ending, so a short body can never name an amount the server must then write out in full.
  - Guard: the server reads the body in fixed buffers and counts the digits as sent, zeros included. It refuses with 413 as soon as the digits before or after the point exceed `agent.budget.amount_intake_max_digits`; `unlimited` means no count limit. It refuses with 400 at the first byte that is not a digit or a single `.`, or when no digit stands on either side of the point. Nothing is truncated.
  - Staging: the digits are staged twice, in batches of the store's chunks per transaction. First they go, as received, into a scratch amount; once the length is known they are aligned at the point and written in hash order to the new amount, and the scratch amount is deleted. Memory stays bounded by a few chunks whatever the length; the disk briefly holds the amount twice.
  - Result: zero, or an amount that fits the inline tier, is refused with 422, because one value has one representation and such an amount is sent as text. Otherwise the amount is sealed in the transaction that inserts its owner row in `token_amount_intake` (who created it, and when; migration `agent_safety/0007`), and the response is 201 with its reference id. With the shipped guard (the inline tier) every intake is refused, so the operator raises the guard first.
  - Failure: malformed input, a dropped connection or a cancelled request deletes the staged amounts, or leaves them `writing` for the sweeper when the delete fails. A partial amount is never sealed. An intake amount is never deleted automatically.
- Limits as large amounts. A window limit beyond the `numeric` limits is stored as a large amount and the setting holds its reference. BUILT:
  - Setting: a window limit setting (`HourlyTokens`, `DailyTokens`, `WeeklyTokens` under the budget section) holds either an amount as text or the id, as UUID text, of a sealed intake amount. A limit given by reference need not fit `agent.budget.in_memory_max_digits`.
  - Check: the Postgres budget store reads the referenced headers first. A spend with more integer digits than a limit is denied from the digit counts alone, before anything is summed or stored. Otherwise each window sum is kept in the streamed form, and each window is decided by the streamed comparer: allowed when the sum plus the spend is at most the limit. Neither the sum nor the limit is materialised.
  - Failure: a reference that is missing, not sealed or not an intake amount, or that fails its integrity check, denies the call and is logged as a data integrity finding. The in-memory budget store cannot read references, so it denies every call while one is set.
  - Report: while any limit is a reference, the retry time of a denial is reported as unknown (the maximum). The remaining count is reported only when it fits `agent.budget.in_memory_max_digits`; otherwise the decision is marked remaining-too-large and carries zero.
- In memory, `TokenAmount` keeps serving every amount that fits a process (the runtime caps one big integer at about 646 million decimal digits). Above the operator-set `agent.budget.in_memory_max_digits` (total digits; default: the inline tier, 147,455) the server never materialises an amount and uses the streamed forms only. A window limit given as text must fit this value; a larger limit is set by reference (above).

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `agent.budget.amount_intake_max_digits` | digit counts before and after the point, or `unlimited` | 131072 and 16383 | install | operator | no; audit entry |
| `agent.budget.in_memory_max_digits` | int | 147455 | install | operator | no; audit entry |
| `agent.budget.large_amount_staging_hours` | int (hours) | 24 | install | operator | no; audit entry |

## 12. Privacy law

**Status: DECIDED.** The platform ships data-subject tools for export, deletion and access. It generates compliance reports in GDPR and SOC 2 style. Instances are private by default. Compliance settings are global when several human members are present.

Design consequences:

- Data-subject tools: an export job per person (JSON plus attachments, `33`), a deletion request that runs crypto-erase where the person's personal fields are concerned (section 9), and an access report that lists the categories held about the person, the purposes, the recipients (model providers and other processors as listed in `05`/`32`), and the retention. Each request is audited and has a due date.
- Compliance reports are generated from the data inventory (`32` section 9), the audit chain (section 5), the retention table (section 9), the access reviews, the incident log and the erasure proofs. The reports are generated, not certified. Each report states its scope and date range.
- The report templates cover GDPR records of processing and data-subject handling, and SOC 2 style control evidence (access, change, availability, confidentiality). Templates are data, so an operator can add a jurisdiction overlay (`32` profiles).
- Private by default: no data leaves the instance unless the operator turns on a route. Outbound telemetry (crash reports, `37` and the telemetry design) defaults to ask. Remote access is off until configured (`32`).
- Privacy profiles: `privacy.profile` (`personal`, `company-global`) and overlays (`32` section 9). When more than one human member is present, the company-global profile applies. It is global, meaning no individual member can override a compliance setting that the owner set for the company.
- Consent and notice for each new member are recorded in the audit chain (`32` section 9).
- Legal review: every template, default and overlay needs counsel before public release. This is not legal advice.

PROPOSED (owner chose these on decision cards, 2026-12-09; pending the owner's typed confirmation): (1) The instance id used in export bundle names and manifests is generated once at setup (a UUIDv7 stored in `privacy_settings.instance_id`, one row per instance) and never changes; the operator setting `compliance.export.instance_id` is only an override. (2) A person's data-subject export covers data sealed under that person's own key (`person_key`) only. Columns sealed under agent-scoped or GC-scoped keys (`column_dek`) are not part of the person's export, because they would expose other members' data or require guessing the owner; the access report states this exclusion. Widening it needs a new owner decision.

OPEN: the list of jurisdictions for the first overlays and the wording of the generated reports. Needs counsel. The owner has not decided the list.

## Work packages (PLANNED)

These are the order in which the decisions are built, not a schedule.

1. Audit chain, checkpoints, verifier and sinks (sections 5.2 to 5.4). Needed by everything that records.
2. Field encryption and per-subject keys, crypto-erase and signed proofs (sections 5.5 and 9).
3. Secrets and leases with instant revoke, per-agent identities (section 10).
4. Roles with floors (section 4).
5. Module manifest, signature check and permission approval (section 1).
6. Biometric assertion and device enrolment spikes (section 8), then sign-in and recovery use.
7. Recovery bundle, restore wizard and drills (section 6).
8. Owner recovery quorum and time lock (section 7).
9. Developer sandbox runner, then verified-tag pipeline (sections 2 and 3).
10. Anomaly rules and auto-containment with undo (section 5.6).
11. Data-subject tools and compliance reports (section 12).

## Testing (PLANNED)

- Chain: a tamper test changes one row and the verifier reports the first mismatch. A truncation test removes the last rows and the anchor catches it.
- Erasure: after crypto-erase, the subject's encrypted fields are unreadable and the chain still verifies.
- Permissions: a module that calls outside its approved set is refused and the attempt is audited.
- Roles: an agent principal cannot be granted a human approval capability. The last owner cannot be removed.
- Recovery: the time lock holds, a cancel by an owner device stops recovery, and k-1 shares fail.
- Biometric: the server rejects an assertion with a stale challenge, a bad signature, or a missing liveness flag.
- Restore: a drill restores a fake-data company from a bundle and verifies the chain from the last checkpoint.
- Sandbox: the fake-data company has no path to real endpoints; a canary token used in the sandbox is detected.

## Questions for the owner

Only the details the owner has not decided:

1. Confirm K5: no cost ceiling that stops work (token quotas only), or name the cost limit you want.
2. Name the external anchoring targets you want by default, or accept the shipped default in section 5.3 (counsel needed for any target outside your control).
3. Give the backup-owner quorum numbers (n and k) and the recovery time lock, or accept the shipped defaults.
4. Confirm that the shipped default for a new install's Passport mount is off, with the operator enabling it per agent.
5. Name the jurisdictions for the first privacy overlays (counsel needed).
6. Decide the Vault and git history erasure mechanism (`33` Q6, C38), or keep it open until counsel responds.
