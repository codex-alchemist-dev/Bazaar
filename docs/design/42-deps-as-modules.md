# 42. Dependencies as modules

Status: DECIDED for the model (owner decisions of 2026-11-13). Design detail below is PLANNED unless marked DECIDED or OPEN. Partly built (checked 2026-11-30): `src/Bazaar.Components.ManagedPostgres` exists and the Host composes it, which is the bundled PostgreSQL this doc describes. As of 2026-11-13 the repo had no dependency manifest, no child-process supervisor for dependencies and no update policy engine; those were not re-checked for 2026-11-30. The current design docs still assume a PostgreSQL 18 that the operator installs by hand (see section 17).

Scope: how third-party software that Bazaar needs at runtime (PostgreSQL, pgvector, pg_search, cache servers, language runtimes) is packaged, versioned, installed, supervised, updated, health-checked, licence-checked and shown to the user. Owner's rule: there is no separate dependency manager. Dependencies use the module machinery.

Depends on: 03-server-host-and-providers.md (host, providers, settings registry), 04-postgres-schema-and-migrations.md (PostgreSQL conventions, migrations), 14-identity-service-and-passport.md (secret custody), 15-security-taint-and-approvals.md (permissions, approvals, audit), 16-agent-vms-and-environments.md (golden images), 20-engine-integration-api.md (engine runtimes), 33-backup-dr-and-export.md (snapshots, restore), 34-testing-strategy.md (test matrix), 37-distribution-matrix-and-packaging.md (what is shipped where), BAZAAR-COMPONENTS.md (manifest model). Owner-cited but not present in this worktree: 41 (module contract, present in the main checkout only), 46 (Kodo health contract), 47 (licence checks), 49 (update policies). This doc links them by number and quotes the owner's wording from the 2026-11-13 brief.

---

## 1. Purpose

Bazaar is one product that must run on a machine where nothing else is installed. The owner's rule for the 2026-11-13 decisions is:

- ZERO EXTERNAL INSTALLS for users. A person who installs Bazaar never runs a PostgreSQL installer, a package manager, a PATH edit, a Docker command or a cache-server setup.
- Dependencies are not a second world. A PostgreSQL server is a module, like Kanban or the Vault, with a manifest, a version, a health contract, a licence record and an update policy.

The result this doc specifies: a user sees one list of modules. Some are first-party features, some are third-party engines that Bazaar hosts, and some are dependencies tagged Deps and 3rd party. They share one install path, one update policy model, one audit trail and one health surface.

## 2. Decisions in force

| # | Decision | Status | Source |
|---|---|---|---|
| D1 | No separate dependency manager. Postgres, pgvector and runtimes are modules tagged "Deps" and "3rd party". | DECIDED | Owner brief 2026-11-13 |
| D2 | PostgreSQL 18 and PostgreSQL 19 are two versions of one module. | DECIDED | Owner brief 2026-11-13 |
| D3 | Update policies are owner-set. The model is in doc 49 (updates). | DECIDED | Owner brief 2026-11-13, gap decisions |
| D4 | Dual-version support: the newest and the stable line are both supported at all times. Beta releases get day-0 support. Installs are never left parked on stable, except LTSC (owner, 2026-11-16: a deliberate, documented exception, see Q4). | DECIDED | Owner brief 2026-11-13; LTSC exception owner 2026-11-16 |
| D5 | ZERO EXTERNAL INSTALLS. PostgreSQL and pgvector are bundled and run as a hidden, supervised child process. | DECIDED | Owner brief 2026-11-13 |
| D6 | Install and Build-from-source are separate documents. | DECIDED | Owner brief 2026-11-13 |
| D7 | Install is a Bazaar-only action. Bazaar performs it, not the user. | DECIDED | Owner brief 2026-11-13 |
| D8 | Dependencies must be AGPL-compatible. Licence is shown to the user. | DECIDED | Owner brief 2026-11-13, licensing |
| D9 | Module trust: signed modules plus declared permissions approved at install. | DECIDED | Owner brief 2026-11-13, gap decisions |
| D10 | Kodo's mandatory module health contract applies to every module, dependencies included. | DECIDED | Owner brief 2026-11-13, Kodo |
| D11 | Configurability rule: undecided details become operator settings with safe defaults; security invariants are not settings. | DECIDED | CLAUDE.md, round 13 |
| D12 | Windows is the first supported host. The Windows build stays OSI-only (no paid components). | DECIDED | CLAUDE.md, DECISIONS-LOG C23 |

Everything marked PLANNED below is design intent. Anything marked OPEN is listed in section 18 with options.

## 3. Vocabulary

- **Module**: the unit the owner talks about. Repo design docs call the same unit a Bazaar Component (BAZAAR-COMPONENTS.md, PROPOSED). This doc uses "module" as the brief does. The term is OPEN for the design set (section 18, Q8).
- **Dependency module** (dep): a module whose origin is a third-party project and whose purpose is to be used by other modules or by the host. It carries the tag Deps.
- **Tag "Deps"**: role. The module exists to support other modules.
- **Tag "3rd party"**: origin. Its code, or the binary it wraps, is written by someone outside Bazaar. A dep is almost always both. A first-party module is never tagged 3rd party. A third-party engine that users run on purpose (for example a marketplace module) is tagged 3rd party but not Deps.
- **Hidden dependency**: a dep that runs as a supervised child process and has no user-facing pane, palette entry or launcher tile. It is still listed in the module manager under Deps (section 12).
- **Line**: one supported major release of one dep, for example PostgreSQL line 18 or line 19.
- **Role**: where a line sits in the install's life: newest, stable, beta or retired (section 5.3).

## 4. What counts as a dependency

Dependencies are classified by category. The category decides the process model and the update default.

| Category | Examples | Process model (PLANNED) | Where it runs |
|---|---|---|---|
| `database` | PostgreSQL | Hidden supervised child of the host | Server host, one per install |
| `extension` | pgvector, pg_search | Loaded into a `database` dep, no process of its own | Inside the database child |
| `service` | Valkey (Linux cache and presence, doc 03), Garnet (Windows cache and presence) | Hidden supervised child of the host | Server host |
| `runtime` | Language runtimes used by engines and agents: Node, Python, Luau CLI for headless checks, a GDScript runner for Godot | Out-of-process runner, started per job | Agent VM golden images (doc 16) or engine adapters (doc 20) |
| `host-runtime` | The .NET runtime that hosts the server | Embedded in the self-contained server publish | Server host |
| `tool` | git, a diff tool, an archiver, a signing helper | Invoked per job, no supervision | Host or VM image |

Boundary with NuGet (PLANNED): NuGet packages used at build time for C# code stay under central package management (Directory.Packages.props). They are not dependency modules and the module manager does not list them as modules. The module manager may show a read-only "compile-time packages" summary generated from the SBOM (section 14). This keeps one package manager per language and avoids a second one. Q9 in section 18 asks whether the owner wants more than that summary.

Runtimes inside VMs are not host installs. A Luau runner used by agents for headless checks, for example, is a `runtime` dep baked into the Linux VM golden image. Roblox Studio itself runs only on the human's Windows desktop (CLAUDE.md) and is not a Bazaar dependency at all.

## 5. Module identity and dual-version support

### 5.1 One module, many lines

PostgreSQL is one module with the id `postgresql`. PostgreSQL 18 and PostgreSQL 19 are two versions of that module, not two modules. The install keeps one module record and a set of installed versions. Each version is an immutable package with its own manifest, SBOM and signature.

Why one module: the health contract, the licence record, the settings keys, the supervisor, the update policy and the audit trail are the same for both lines. Two modules would double all of them and let the two lines drift.

Why lines still matter: the on-disk data format changes between majors. A line-19 data directory cannot be opened by line 18 binaries. Section 10.3 covers the consequences.

### 5.2 Version scheme (PLANNED)

- `version` is SemVer of the upstream release, normalised to three parts. PostgreSQL `18.6` becomes `18.6.0`. pgvector `0.8.1` stays `0.8.1`.
- `packageRevision` is an integer that Bazaar increments when it rebuilds the same upstream version (a packaging fix, a changed recipe, a new signature). Ordering is by `version`, then `packageRevision`.
- Ranges (section 9) apply to `version` only. A rebuild never changes what a range matches.

The major part of a dep's `version` is the upstream major. A new upstream major always starts a new line.

### 5.3 Roles and lines (PLANNED)

A line's role is a property of the install's registry, not of the package. A package never declares itself "stable". The registry assigns roles:

| Role | Meaning | Who gets it |
|---|---|---|
| `newest` | The latest GA line Bazaar supports. Default for new installs. | Every channel except LTSC |
| `stable` | The previous major line, still supported upstream and still fully tested by Bazaar. The fallback and rollback target. | Every install that has moved to a newer line, and LTSC |
| `beta` | An upstream pre-release. Day-0 CI track. Never a supported line for Stable or LTSC installs. | Beta and Alpha channels only, and only after the CI matrix is green (5.4) |
| `retired` | Upstream end of life, or the owner retired it by policy. Read-only in the module manager. Existing data must be migrated off it first. | Nobody new |

Dual-version support, as the owner wrote it, means: at any time Bazaar supports two GA lines of each database-class dep, the newest and the stable line. The stable line is a supported place to be, but it is not a place to stop. Installs move forward under their update policy (section 10). The one deliberate exception is the LTSC channel (Q4 in section 18).

When PostgreSQL 19 reaches GA (expected around 2026-11-19 per the owner brief), line 19 becomes `newest` and line 18 becomes `stable`. Line 17 is not shipped once it leaves upstream support, which the upstream policy decides, not Bazaar.

### 5.4 Day-0 beta track (PLANNED)

- When upstream publishes a beta or release candidate, a CI job builds that artifact the same day and runs the full matrix (section 16) against it. The target is that the matrix result exists before the upstream announcement is widely read, not a fixed hour count.
- A beta is shown in the module manager as a candidate with its test result. It is installed only on Beta or Alpha channels, and only when the operator chooses it.
- A beta never replaces a GA line automatically. Its promotion to `newest` happens when upstream GA arrives and the GA artifact passes the same matrix.

### 5.5 Data format per major (DECIDED consequence, PLANNED mechanics)

A major upgrade changes the data format. Bazaar never performs an in-place major upgrade of a data directory without the steps in section 10.3. Downgrade of a data directory is not supported by PostgreSQL, so the rollback path is restore of a snapshot, never a reverse upgrade.

## 6. Zero external installs: the bundled, supervised database

### 6.1 What the user sees

The user installs Bazaar. The installer (doc 37) carries the PostgreSQL and pgvector packages for the platform. First run creates the data directory and starts the database. The user is never asked to install PostgreSQL, to choose a port for it, or to set a superuser password. If the wizard offers a choice, it is "database: bundled" (the only option by default, see Q2 in section 18).

The module manager shows the database under Deps with the Bazaar badge "bundled" and the state "running". The database has no palette entry, no launcher tile and no tray icon.

### 6.2 Process model (PLANNED)

- PostgreSQL runs as a child process of `Bazaar.Server.Host` (doc 03). The host is the Windows service or the systemd unit. PostgreSQL is not registered as a service of its own, with no Services entry and no `postgresql` service name.
- The host supervises it: start, liveness watch, crash restart with backoff, and a circuit breaker after repeated crashes, which opens the readiness gate and raises a Kodo incident (doc 46). Restart rules follow Kodo's crash-only design: the database recovers by its own WAL replay, and the host never edits its files.
- Tree kill: on Windows the database process and its children join a Job Object with kill-on-close, so a host crash cannot leave an orphaned `postgres.exe`. On Linux the child is started with the parent-death signal set, and the systemd unit uses the same cgroup kill mode. Both are tested (section 16).
- The host owns the process handle. No other process can start, stop or reconfigure the database. Operators use the host's CLI or the module manager, and every action is audited (doc 15).

### 6.3 Start and stop order (PLANNED)

Start: data directory check, then database start, then extension check (pgvector loaded at the right version), then migrations (doc 04, `migrate`), then readiness for the database role. The host does not accept GC appends before readiness.

Stop: the host first drains GC appenders and turns off new turns (doc 03, shutdown budget `host.shutdown_timeout_seconds`), then stops the database with a smart-then-fast shutdown and a final checkpoint, then exits. A stop that exceeds the budget uses fast shutdown and records the event. The database is never killed as a first step, because that is the only way to get WAL replay on the next start.

### 6.4 Networking and credentials (DECIDED invariant, PLANNED mechanics)

- The database listens on loopback only. On Windows that is `127.0.0.1` TCP. On Linux it is a Unix socket in the data root, with loopback TCP as an alternative. No LAN listener is ever created. This is a security floor (section 15), not a setting.
- The port is chosen at install from the dynamic range, checked for collision, and stored in config. The default 5432 is never used, so a user's own PostgreSQL, if any, cannot collide and is never touched.
- The superuser and application passwords are generated at install with a CSPRNG. They are stored through the secret custody of doc 14, never as command-line arguments (which are visible in the process list) and never in plain config. The connection string is built in memory by the host.
- `pg_hba.conf` is generated by the host and allows only the host's application role over loopback with SCRAM authentication.
- Data checksums are enabled at `initdb`. This is an invariant, not a setting, because it cannot be changed after initialisation.

### 6.5 Extensions (PLANNED)

- pgvector is bundled in every platform package. It is an `extension` dep that requires a `database` line. Its artifact is built per database line, because a compiled extension is tied to a major (section 8.3).
- pg_search (BM25) is bundled on Linux only, behind the search provider (doc 03, doc 04). On Windows the search provider stays on Postgres full-text search, which keeps the Windows build OSI-only (DECISIONS-LOG C23). pg_search's licence is covered in section 13.

### 6.6 Failure the user can act on

When the bundled database cannot start, the module manager shows a plain reason with a fix: "port 49152 is taken by another program: pick another port (auto)", "data directory is on a volume with less than 2 GiB free", "data directory was written by line 19 but the bundled line is 18: start the line 19 package or restore a snapshot". Each has a one-click fix or a runbook (Kodo, doc 46). No message asks the user to install PostgreSQL.

### 6.7 External connection (OPEN)

Some operators already run a managed PostgreSQL. Whether Bazaar may connect to one is Q2 in section 18. If allowed, it is an advanced setting, hidden by default, never offered as an install step, and it never installs or modifies the server. The health contract and the version rules still apply to it.

### 6.8 Managed host connection [PROPOSED, 2026-12-10, owner approval pending; nothing here changes a DECIDED line]

**Gap this closes.** `storage bootstrap` (doc 63 section 10) creates the volume, the KEK and the cluster, and records the cluster's system identifier. The host still refused to start without `Bazaar:Host:DatabaseConnectionReference`, and `migrate`, `kek`, `enrol-code` and `github-app` resolved that reference directly, so a Managed install never reached its own cluster. The seam below is the missing piece. It adds no setting that lowers a floor.

- *One port.* `IHostConnectionSource` (module `Bazaar.Server.DatabaseConnection` with `.Abstractions`, a kernel module that cannot be disabled, because nothing starts without a database). `AcquireAsync` returns a lease that holds the connection string and, when the lease started the cluster itself, stops it again on dispose. Two implementations: **External** resolves `DatabaseConnectionReference` through the secret resolver; **Managed** derives the connection from the cluster. `Bazaar:Database:Mode` picks one. The serving host's data source and every operator command that needs the database take it from this port, and none of them reads `DatabaseConnectionReference` itself. Inside the serving host the cluster is started once, by the managed service, and the lease only reads it.
- *The reference.* `DatabaseConnectionReference` is required in External mode. In Managed mode it must be blank, and setting both is a configuration failure that names both keys (the host does not guess which one wins).
- *Derivation.* The connection string is built in memory from the cluster's loopback address and port (`Bazaar:Database:ListenAddress`, `Port`), the role chosen by `HostConnectionRole` (the owner role named by `SuperuserName`, or the application role below), its password read from the sealed store, and the database `postgres`. It never reaches configuration, the environment, a log line or a child process's command line (section 6.4).
- *Start discipline.* The Managed source never creates a cluster. It starts it only after the data volume guard has verified the volume and the cluster's directories resolve inside it, and after the marker's system identifier equals `pg_controldata` (doc 63 section 5). A missing cluster is `data_volume_not_initialised` (exit 78). An operator command that starts the cluster (`migrate`, `kek`, `enrol-code`, `github-app`) takes the same instance lock as the host, so it refuses while a host runs, and stops the cluster when its lease ends if it started it.
- *Sealed password store.* The superuser password is generated at `storage bootstrap` and kept sealed under the identity KEK (doc 14), in the `KekSealedValue` layout (KEK id, then the wrapped bytes), in the file `managed-postgres-superuser.sealed` beside the older store, with a fixed purpose label as associated data (the install id is not known yet when setup first saves the password). The store reports itself unusable when the host has no KEK, and the machine-keyed store then stays in charge; where several stores are registered the one with the highest `Priority` wins, so the choice does not depend on registration order. The KEK is opened the same way the start preflight opens it, without the audit decorator, so reading the password never writes an audit row that needs the database. Where the KEK provider is `dpapi` the store is therefore DPAPI-protected by the same custody, and the separate Windows password store is only read to move an older install. An install from before this section holds the password in the machine-keyed store (AES-256-GCM, systemd credential or machine id); the next `storage bootstrap` reads it, seals it under the KEK, writes the new file and removes the old one. Development hosts with the data volume opt-out (doc 63 section 8) have no KEK and keep the machine-keyed store.
- *Loopback only.* The managed server listens on loopback TCP and opens no Unix socket (it sets `unix_socket_directories` to empty on POSIX, because the distribution default folder, for example `/var/run/postgresql` on Debian, is not writable by the service account).
- *Apply step.* The setup apply holds a plan that asks for a section no step covers (doc 45 section 1.3), and a Managed install must name `database.dataRoot` for `storage bootstrap`, so the `database` section needs a step. A step `database.connection` (optional module `Bazaar.Server.DatabaseConnection.Setup`, order 25, after `storage.volume`) covers it and creates nothing: it checks that `database.dataRoot`, when set, is the host's `Bazaar:Host:DataRoot`, and, in Managed mode, that `database.postgresMajor` is the `Bazaar:Database:Major` the cluster runs. A mismatch fails the apply with one line that names both values and no secret. Running it again changes nothing.
- *Two roles (PROPOSED, 2026-12-10; closes the drift this section recorded).* The **owner role** is the cluster superuser named by `SuperuserName`. Only `migrate` uses it, because the migrations create extensions and roles, and cluster maintenance (backup dumps). The **application role** (`Bazaar:Database:ApplicationRoleName`, default `bazaar_host`) is what the serving host and the data-only operator commands (`kek`, `enrol-code`, `github-app`, the setup apply) connect as, through `IHostConnectionSource.AcquireAsync(HostConnectionRole.Application, ...)`. It is a plain login with no superuser, create-database, create-role, replication or row-security-bypass right, and a member of `bazaar_app`, the group the migrations already grant to. `storage bootstrap` creates both roles, starting the cluster for the length of the statements, generates the role's password with a CSPRNG and seals it under the identity KEK in its own file (`managed-postgres-superuser.application.sealed`, its own purpose label, so the two sealed files cannot be swapped). Running bootstrap again repairs a missing role and never changes a sealed password. The password never reaches configuration, the environment or a command line.
- *Grants after migrate (PROPOSED).* The migrations address only some tables. At the end of a successful `migrate` in Managed mode the owner gives `bazaar_app` `SELECT, INSERT, UPDATE, DELETE` on every table, `SELECT` on every view and `USAGE, SELECT, UPDATE` on every sequence whose ACL is NULL, meaning no migration ever granted or revoked on it, and `USAGE` on every schema. An object a migration did address (the audit log, the secret store and the soul versions after `REVOKE ALL ... FROM bazaar_app`, and every object with a column-level or narrower grant) is left exactly as written. No DDL, `TRUNCATE`, `REFERENCES` or `TRIGGER` right is ever granted, and an External database is never touched: its grants are the operator's.
- *Where there is no KEK (PROPOSED).* A development host with the data volume opt-out has no KEK, so it cannot seal the role's password: it creates no application role and connects as the owner role, as before. A host that has a KEK but no application role (an install from before this line) refuses to start with the command that creates it (`storage bootstrap`), instead of falling back to the superuser.
- *Install scripts.* The Linux and Windows install scripts run `storage bootstrap --setup-plan <file>` before the first start, set `Bazaar:Database:Mode=Managed` and the bundle root, and do not create a database or role themselves, and no longer switch off the first-run default agent seed: the Vault the seed needs is created by the `vault.default` step. On Linux the host runs as a dedicated `bazaar` service account, never root, because PostgreSQL refuses to run as root. A production install asks for a `luks2` volume (needs `cryptsetup` and the volume unit); `--development` selects `dev-plain` with `DOTNET_ENVIRONMENT=Development` (doc 63 section 8) for CI and contributors.

## 7. Install and Build-from-source are separate documents

D6 and D7 are DECIDED. This doc defines the module. The two paths are documented separately (planned, names to be set when written):

- **Install** is the user path. Bazaar installs its own dependencies from a signed release package. The package contains every dep line Bazaar supports for that platform, already built, tested and signed. The user does nothing except accept the install and the declared permissions (D9). No package manager, no compiler, no network fetch of upstream code. The only network use is the Bazaar release channel and the upstream-independent update feed (doc 49).
- **Build-from-source** is the developer, distribution and auditor path. The same recipes build the same dep lines from pinned upstream sources (tag and commit SHA). The output is a package with its own SBOM and provenance record. Reproducible builds are a later goal (brief, supply chain). Build-from-source may run on the operator's machine, which is why it is a separate document with its own prerequisites.

Doc 37 remains the distribution matrix: which artifact exists for which platform and channel. Dep packages get rows there when the install and build documents exist. This doc does not change the matrix.

## 8. Module manifest for dependencies (PLANNED)

A dep uses the Bazaar Component manifest (BAZAAR-COMPONENTS.md section 2) with the dependency fields below added. There is one manifest format, `bazaar-component.json`, for first-party and third-party modules. The first-party form is a static `ComponentManifest` on the type, and the file form is the same data.

Deps and written modules share one graph (BAZAAR-COMPONENTS.md section 4.1, owner 2026-11-16). A dep's `requires` may name a written module, and a written module's `dependsOn` may name a dep, in either direction. Hard edges stay acyclic and are checked at install. Soft edges may be mutual and never set start order. The dependency manifest is the same record as the component manifest with `kind: dependency`, not a second format.

### 8.1 Fields added for deps

| Field | Type | Meaning |
|---|---|---|
| `kind` | `dependency` (new value, see Q8) | Marks the module as a dep. |
| `category` | `database`, `extension`, `service`, `runtime`, `host-runtime`, `tool` | Process model and update default (section 4). |
| `tags` | array, must include `Deps` on every dep, and `3rd party` when `origin` is `third-party` (owner, 2026-11-16) | Shown in the module manager filter. A first-party dep never carries `3rd party`. |
| `origin` | `first-party` or `third-party` (owner, 2026-11-16). Required. Decides whether the `3rd party` tag is required. | Who wrote the code. Set by the publisher, and covered by the signature. |
| `upstream` | object: `project`, `version` (as published), `homepage`, `releaseDate` | Where the code comes from. |
| `packageRevision` | integer | Bazaar rebuild counter (section 5.2). |
| `lines` | array of `{ "line": 18, "requires": {...} }` for a multi-line dep | Lines this package belongs to. The role is not in the manifest (5.3). |
| `provides` | array of contract names | Example: `database:postgresql`, `vector:pgvector`, `search:bm25`. |
| `requires` | array of `{ "id", "range" }` | Other modules this dep needs, with NuGet interval ranges (section 9). |
| `artifacts` | array per platform and per line | Files, sizes, SHA-256, signature, for which line. |
| `lifecycle` | object | How the host starts, stops and probes the process (section 6.2). |
| `health` | object | The Kodo health contract hook (section 11). |
| `permissions` | array | Declared permissions (section 14.3). Approved at install (D9). |
| `licence` | object | SPDX expression, OSI flag, AGPL-compatibility verdict, notice file (section 13). |
| `sbom` | object | Reference and hash of the SBOM for this package. |
| `build` | object | Recipe reference, upstream tag and commit, toolchain versions. Present in build-from-source output. |
| `visibility` | `hidden` or `listed` | Whether the module has any user-facing surface. Hidden deps still appear under Deps in the module manager. |
| `update` | object | Default update policy hints for doc 49. Hints only; the owner's policy wins. |

### 8.2 Example (PLANNED, illustrative values)

```json
{
  "id": "postgresql",
  "name": "PostgreSQL",
  "version": "18.6.0",
  "packageRevision": 3,
  "kind": "dependency",
  "category": "database",
  "tags": ["Deps", "3rd party"],
  "trust": "third-party",
  "process": "out-of-process",
  "visibility": "hidden",
  "upstream": {
    "project": "PostgreSQL",
    "version": "18.6",
    "homepage": "https://www.postgresql.org/"
  },
  "provides": ["database:postgresql"],
  "requires": [],
  "artifacts": [
    { "platform": "win-x64", "sha256": "<hex>", "size": 0, "signature": "<ref>" },
    { "platform": "linux-x64", "sha256": "<hex>", "size": 0, "signature": "<ref>" }
  ],
  "lifecycle": {
    "start": "bin/postgres",
    "dataDir": "data/postgresql",
    "listen": { "windows": "loopback-tcp", "linux": "unix-socket" },
    "shutdown": { "mode": "smart", "fallbackMode": "fast", "fallbackAfterSeconds": 20 },
    "ports": "auto"
  },
  "health": {
    "liveness": { "probe": "supervisor-heartbeat", "timeoutSeconds": 5 },
    "readiness": { "probe": "protocol-ping", "timeoutSeconds": 5 },
    "dependencies": [{ "probe": "extension-loaded", "name": "vector", "range": "[0.8.0,)" }],
    "selfTest": { "schedule": "weekly", "steps": ["vector-roundtrip", "checksum-verify", "restore-drill-sample"] },
    "critical": true
  },
  "permissions": [
    { "id": "fs.dataRoot", "access": "read-write", "scope": "data/postgresql" },
    { "id": "net.listen", "scope": "loopback", "ports": "auto" }
  ],
  "licence": {
    "spdx": "PostgreSQL",
    "osi": true,
    "agplCompatible": true,
    "noticeFile": "NOTICE/postgresql.txt"
  },
  "update": { "securityPolicy": "auto", "majorPolicy": "manual" }
}
```

The example is an illustration. The `artifacts` hashes, the notice path and the exact probes are set by the recipe when the dep is built, and the licence block is verified by the licence scan (section 13), not copied from here.

### 8.3 pgvector and per-line artifacts (PLANNED)

An extension is compiled against a specific database major, so its package carries one artifact per line it supports:

```json
{
  "id": "pgvector",
  "version": "0.8.1",
  "packageRevision": 1,
  "kind": "dependency",
  "category": "extension",
  "tags": ["Deps", "3rd party"],
  "requires": [{ "id": "postgresql", "range": "[18.0.0,20.0.0)" }],
  "artifacts": [
    { "forLine": 18, "platform": "win-x64", "sha256": "<hex>" },
    { "forLine": 19, "platform": "win-x64", "sha256": "<hex>" }
  ]
}
```

Consequence: the pgvector package is not ready for a database line until an artifact for that line exists. The resolver (section 9) refuses to move the database to a line that has no matching extension artifact. This is a preflight check in section 10.3.

### 8.4 Rules

1. `id` is unique per install and stable across versions.
2. A dep package is immutable. A fix is a new `packageRevision`.
3. A dep manifest may not declare a role, a channel or an update policy as a fact. Those belong to the registry and to doc 49.
4. Every third-party dep has `Deps` and `3rd party` in `tags`. The manifest is rejected at load otherwise.
5. A dep with `visibility: hidden` must have no pane, palette entry or launcher tile. The manifest validator enforces this by checking the component's registered surfaces.
6. The manifest is data. The kernel reads it before any dep code runs, so a bad graph fails at start with the ids named (BAZAAR-COMPONENTS.md section 3).
7. A dep or module that fails verification during a company rebuild is retried a bounded number of times. If it still fails, the rebuild stops and the failure is reported. If a retry passes, the build proceeds, and the report still says that it needed several retries. Clients stay on their current build until a rebuild succeeds (owner, 2026-11-16; bounded retry as in #558, doc 41 section 10.2).

## 9. Version ranges and resolution (PLANNED)

- Range syntax is NuGet interval notation: `[18.0.0,20.0.0)` means 18 up to but not including 20. One syntax for the whole product, matching the .NET tooling the repo already uses.
- A module requires another module with a range. The resolver picks the highest version that satisfies every requirement, is installed or installable, and whose role the install's line setting allows.
- Line preference is a setting: `deps.postgresql.line` (section 15). `newest` picks the newest GA line in range. `stable` picks the stable line. `pinned:<version>` picks exactly that version and is audited.
- Beta versions are excluded from every range unless the range names a prerelease explicitly, and the channel allows it.
- Resolution is deterministic and recorded. The module manager shows the resolved graph and the reason for each choice ("newest in range, line 19, GA, extension artifacts present").
- The resolver never installs a version outside the owner's policy window (doc 49). Resolution that would need one stops with a decision request for the owner.

### 9.1 Compatibility matrix

The module manager shows the matrix that doc 49 and the brief call for: rows are dependent modules, columns are the dep lines, cells say satisfies, fails or untested. An untested cell is shown as a warning, and a fail cell blocks the move that would create it.

## 10. Update policies (owner-set; model in doc 49)

The update model belongs to doc 49. This section says how it applies to deps. Doc 49 is not in this worktree, so the names below are the brief's words and may change when doc 49 lands.

### 10.1 Defaults for deps (PLANNED)

The owner's default is automatic for security and manual for everything else. Applied to deps:

| Change | Default | Notes |
|---|---|---|
| Security patch on a line in use | Auto, in the maintenance window, after a snapshot | Doc 49 default. Rollback is automatic if the health contract fails. |
| Non-security patch on a line in use | Manual | Owner can set auto per module. |
| New minor, same line | Manual | |
| Beta or release candidate | Never automatic | Shown as a candidate with its matrix result (5.4). |
| New GA major line (for example 19 when 18 is in use) | Manual, requires owner approval, runs the section 10.3 procedure | Installs keep their line until the owner approves the move. |
| Retirement of a line | Manual, with a migration plan | Existing data must move off the line first. |

Policies can be set per module, category, version type and channel, with conditions and maintenance windows (doc 49). Pin, defer and skip are available for any dep. Role approvals and delegation follow doc 49.

### 10.2 Dual-version consequence

Because both lines stay supported, an owner who defers the line 19 move is not stuck: line 18 gets its own security patches from Bazaar, and line 19 can be adopted at any time. Deferral has a visible age. After a configurable number of days (setting `deps.update.deferWarnDays`), the module manager and Kodo show the dep as aging. The owner can accept the age, but it is never hidden.

### 10.3 Major line move (PLANNED)

A move from line 18 to line 19 runs as one audited procedure:

1. Preflight: a line-19 artifact exists for every installed extension (pgvector, and pg_search on Linux). Disk space covers the snapshot and the upgrade. Kodo reports green on the current line. The last restore drill is recent enough (doc 33).
2. Snapshot: stop GC appenders, take a base backup and a file-level snapshot of the data directory through doc 33, and record the snapshot id. The snapshot is kept for the retention period in doc 33, not deleted after success.
3. Dry run: restore the snapshot into a scratch data directory running the target line. Run the migrations of doc 04 and the GC consistency checks (row counts and maximum sequence per GC, as in doc 33). The dry run result is shown to the owner.
4. Switch: stop the old line, upgrade the data directory with the method in Q6, start the new line, run migrations.
5. Verify: the health contract (section 11) must be green for the new line, and GC consistency checks must pass. The new line becomes `newest` and the old line becomes `stable` only after this step passes.
6. Rollback: because downgrade is not supported, rollback means stopping the new line, restoring the snapshot into the data directory, and starting the old line. A failed Verify or a failed Switch rolls back automatically inside the window set by doc 49 (owner decision, 2026-11-15; a failed Switch may have partly changed the data directory). Failures in Preflight, Snapshot or DryRun change nothing live and do not roll back. After the window, rollback is a manual runbook step.
7. Retry (owner decision, 2026-11-15): after an automatic rollback the move runs again from Preflight, with bounded attempts and exponential backoff (PLANNED defaults: 3 attempts, waits of 10 then 20 minutes, never more than an hour, all operator-configurable). Only a rolled-back move is retried. When every attempt rolls back, the move halts and the owner and Kodo are told; no further attempt runs without the owner.

**Rollback of `bazaar db upgrade` [PROPOSED, 2026-12-12, owner approval pending].** For the `pg_upgrade` path (doc 33 "PostgreSQL major upgrade, 18 to 19") the untouched older data directory is the rollback, and `bazaar db rollback --to <older major> --confirm [--keep N]` is the command that uses it. After `db upgrade` moved the data volume marker (doc 63 section 5), the host refuses the older directory with `data_volume_identity_mismatch`, so the directory alone is not enough. The command: refuses while a cluster listens on the managed port; goes exactly one major back from `Bazaar:Database:Major`; refuses when either data directory has no `PG_VERSION`; refuses without `--confirm`, because everything written to the newer cluster since the upgrade is not in the older directory; takes a verified `pg_dump` of the newer cluster first (the only copy of that data, kept under the same retention) and stops if the dump fails; then moves the marker's system identifier from the newer cluster to the older one, only when the marker records the newer one (or none), by the same rule and callback as the upgrade, so a rollback can never bless a swapped cluster; and changes neither data directory. It prints the dump path and the one setting left to the operator (`Bazaar:Database:Major` back to the older major). The newer directory is kept, so `db upgrade` can run again after the cause is fixed. A rollback does not apply to the dump-and-restore path, whose rollback is the restore of the snapshot above.

Every step writes an audit event (doc 15) with the snapshot id and the approving role.

## 11. Health contract hook (Kodo, doc 46)

Kodo's module health contract (D10) has four probes: liveness, readiness, dependencies and self-test. Every dep implements them. The contract tests of doc 46 enforce this in CI, so a dep that cannot answer them does not ship.

| Probe | PostgreSQL line | pgvector | Valkey and Garnet (planned) |
|---|---|---|---|
| Liveness | Supervisor heartbeat from the child; the host sees the process | Not applicable (no process) | Heartbeat from the child |
| Readiness | Protocol ping over the loopback or socket, and the application role can connect | Extension loaded in the database, at a version in range | Protocol ping with a set and get on a reserved key |
| Dependencies | Disk free below `host.health.disk_used_warn_percent`; the running line equals the installed line | The database line is in the pgvector artifact's `forLine` set | Memory under warn threshold |
| Self-test (scheduled) | Checksum verification, sampled restore drill (doc 33), migration level check | Vector round trip (insert, nearest-neighbour query, delete) | Round trip and eviction check |

Drift is a first-class failure. The running upstream version must equal the installed package's `version`. A mismatch turns the dep red, because it means something replaced a binary outside Bazaar's path.

Failure mapping: a failed critical probe (`critical: true`) opens the readiness gate of every dependent module and raises an incident (doc 46 incident mode). Non-critical failures are amber. Every state change is an audit event.

Kodo's 0-100 score counts deps like any module. Chaos mode (owner-enabled, sandbox copy only, doc 46) may kill the database child in the sandbox to test recovery. It never runs against the production data directory.

### 11.1 Valkey cache dependency (PROPOSED)

The Linux cache and presence dependency is the module `valkey` (`service` category, section 4). Its project layout, child process, probe details and settings gaps are in doc 40 section 4c, and they are PROPOSED. Its probes are the Valkey row of the table above, and none is critical. The failure mapping for this module is:

- A cache outage is `degraded` (amber), never `failing` (red). Dependent modules keep running, and no readiness gate opens. This follows C07 and doc 03: the cache holds cache and presence only, and GC fan-out is Postgres NOTIFY.
- Each state change is an audit event. A child that exhausts its restart backoff stays amber, not red, and raises no incident.
- The Windows counterpart, Garnet, is a later module behind spike S2 and is not covered here.
- Every Valkey probe is non-critical (explicit). The self-test is config-level for now: the eviction policy and memory cap are read back from the server. The behavioural fill test is deferred (doc 40 section 4c.4).

## 12. How the module manager shows Deps (PLANNED)

- A Deps section in the module manager, with two filter chips: Deps and 3rd party. A dep matches when its tags say so. Chips combine. The palette command for the view has a mnemonic (to be assigned in the mnemonic map of doc 41; Q10), with no Ctrl chords.
- Each row shows: name, line and version (for example `PostgreSQL 18.6.0, line 18, role stable`), state (running, stopped, degraded, aging, candidate), dependents (which modules use it), update status under the policy in force, licence chip (SPDX and the compatibility verdict), health score from Kodo, and source (bundled, built from source, or external if Q2 is accepted).
- A hidden dep shows a "hidden" marker and its supervision details. It has no user action besides the module-level actions.
- Actions are gated by role (custom roles, DECIDED): view, pin, defer, skip, approve move, restart, roll back. Each action is audited and the audit entry names the role.
- The compatibility matrix (section 9.1) is one tab of the same view.
- The licence block is always visible, with the notice file one click away (D8).
- No dep row offers "install", "uninstall" or "edit the path" for a bundled dep. Those controls exist only for external connections if Q2 is accepted.

## 13. Licence checks (link doc 47)

Doc 47 holds the licence checks in full. This section states the rules that apply to deps. Doc 47 is not in this worktree.

### 13.1 Rules (DECIDED where marked, PLANNED otherwise)

1. Dependencies must be AGPL-compatible (DECIDED, D8).
2. The Windows build is OSI-only (DECISIONS-LOG C23). A dep licence must therefore be OSI-approved, not only AGPL-compatible. A source-available licence that is not OSI-approved is refused for every platform by default (PLANNED). Doc 47 owns the allowlist.
3. The licence is recorded in the manifest as an SPDX expression and verified by a licence scan of the shipped files and the SBOM at build time (PLANNED). A manifest claim alone is never enough.
4. The install refuses a dep whose verdict is incompatible. No override exists for bundled deps. A third-party dep that is compatible but unverified installs with a warning, following the marketplace rule (DECIDED, brief).
5. The licence is shown to the user before install and in the module manager (DECIDED, D8).
6. Notices are shipped with the package, generated from the SBOM, and the module manager links them.
7. A copyleft dep that is compatible but still needs counsel review shows "counsel review pending" until counsel closes it. This is the case for pg_search (below).

### 13.2 Expected licences for the named deps (to be verified by the scan, not assumed)

| Dep | Expected licence | Verdict | Note |
|---|---|---|---|
| PostgreSQL | PostgreSQL License (permissive, OSI) | Compatible | Notice shipped |
| pgvector | PostgreSQL License | Compatible | Notice shipped |
| pg_search | AGPL-3.0 | Compatible with AGPL, counsel review pending | doc 04 says bundling needs counsel; Linux only (section 6.5) |
| Valkey | BSD-3-Clause | Compatible | |
| Garnet | MIT | Compatible | |
| .NET runtime | MIT | Compatible | Notice shipped with the self-contained publish |

These are expectations. The licence scan decides, and a mismatch fails the build.

### 13.3 The module exception covers Deps (owner, 2026-11-16, DECIDED)

The AGPL core carries a written module exception for modules that use the public module API (brief, licensing). The owner decided on 2026-11-16 that the exception also covers Deps. A dep is a module for this purpose, so the exception applies to it in the same way. Doc 47 section 6 carries the wording. Counsel reviews the wording and the licensing before the first public release, and that review is still required.

### 13.4 Contribution terms

Doc 47 and CONTRIBUTING.md govern contributions. CONTRIBUTING.md uses DCO only; the brief adds a CLA for core code. A dep recipe is build tooling, and whether it needs the CLA is part of the open licensing question (section 17).

## 14. Supply chain and trust (PLANNED)

### 14.1 Build and verification

- Each dep line has a recipe in the repo: upstream source pinned by tag and commit SHA, toolchain versions, build flags, and the expected output hashes.
- Upstream verification: source archives are checked against a pinned SHA-256 and against the upstream signature where one is published. For Windows binaries the source of truth is Q1 in section 18.
- Source-compile pipeline (Q1 path a, built in parallel with path b): `packaging/postgres/source/` holds the pins (`sources.txt`, PostgreSQL 18 and 19 candidate, pgvector), the Linux build (`build-from-source.sh`), the Windows build (`build-from-source-windows.ps1`, Meson and Ninja under MSVC, pgvector with nmake), a bundle checker, and a throwaway-cluster smoke test. Output has the same folder layout as the upstream bundle and a `SHA256SUMS` file. Its manifest says `signed=false` until the module signing key and its format are defined (open item, see section 18).
- Known difference (Windows source build): no OpenSSL or zlib is pinned for Windows yet, so that build uses `-Dssl=none -Dzlib=disabled`. The Linux build uses `--with-openssl --with-zlib`. Parity is an open item.
- The build runs in CI on a clean image. The output gets an SBOM, a provenance record (inputs, recipe hash, toolchain), and a signature by the Bazaar module signing key. Signing keys stay on the build side (brief, releases), and an operator's own build signs with the operator's key.

### 14.2 Signing and trust

- Signed modules plus declared permissions approved at install (D9). For a bundled dep, the approval is the signed release the user installs, and the module manager shows the declared permissions before install.
- Verified tag: the marketplace tag (automated checks, human review, monitored sandbox run, auto-revoked on a failing later version) applies to third-party deps offered through the marketplace. Bazaar's own dep packages get the same automated checks and a human release review. Their tag is shown as "first-party build" (PLANNED).
- A dep never runs inside a dev sandbox. Dev sandboxes (full tier, DECIDED) are for modules under development. Bundled deps run supervised, as described in section 6.

### 14.3 Permissions

Deps declare permissions in `permissions` (section 8.2). The set is deliberately small:

- `fs.dataRoot`: read and write, scoped to the dep's data directory.
- `net.listen`: loopback only, scoped ports. Any broader scope is refused by the validator (security floor).
- `proc.child`: not granted to deps. A dep does not spawn processes outside its own tree.
- `secrets`: not granted to deps. Secrets are injected by the host when needed (doc 14).

## 15. Settings registry rows (PLANNED)

Rows follow the doc 03 registry format. Keys are dotted and prefixed by area. Changes are audited.

| Key | Type and values | Default | Scope | Who may change | Approval needed |
|---|---|---|---|---|---|
| `deps.postgresql.line` | `newest`, `stable`, `pinned:<version>` | `newest` on new installs; existing installs keep their current line | install | operator | Yes, owner tier, for a move to a new major |
| `deps.postgresql.port` | `auto` or integer 1024 to 65535 | `auto` | install | operator | No |
| `deps.postgresql.external` | bool | `false` | install | owner | Yes, owner tier (Q2) |
| `deps.postgresql.listen` | `auto` (loopback TCP on Windows, socket on Linux) | `auto` | install | not settable below the floor | Not a setting: loopback only |
| `deps.extensions.pgSearch` | `auto`, `off` | `auto` on Linux; not offered on Windows | install | operator | No |
| `deps.update.deferWarnDays` | int, 7 to 365 | 60 | install | operator | No |
| `deps.health.selfTestSchedule` | `weekly`, `daily`, `off` | `weekly` | install | operator | No; `off` raises a Kodo amber |
| `deps.valkey.managed` | bool | `true` on Linux | install | operator | No; `false` uses an external endpoint whose password comes from the secret store (doc 14) (PROPOSED, doc 40 section 4c) |
| `deps.valkey.binaryPath` | path or `auto` | `auto` (the bundled `valkey-server`) | install | operator | No |
| `deps.valkey.runtimeDirectory` | path | `/var/lib/bazaar/valkey` (PROPOSED; overridable by this setting) | install | operator | No |
| `deps.valkey.managedPort` | int 0 to 65535 | `0` (a free loopback port per child start) | install | operator | No; loopback is not a setting |
| `deps.valkey.maxMemoryMegabytes` | int, 16 to 65536 | `256` | install | operator | No |
| `deps.valkey.memoryWarnPercent` | int, 50 to 100 | `80` | install | operator | No |
| `deps.valkey.parentDeathWrapper` | `setpriv` (Linux), `none` | `setpriv` | install | operator | No; `none` refuses a managed start (floor) |
| `deps.valkey.startWindowSeconds` | int, 1 to 120 | `30` | install | operator | No |

Security floors, not settings: loopback-only listening, data checksums on, generated credentials, no deps with `proc.child` or `secrets`, no non-OSI licence. For the Valkey module (PROPOSED, doc 40 section 4c.1): loopback-only listening, a generated per-run password for the managed child (rotated on every start, held in memory), and a parent-death mechanism required for a managed start. An external Valkey takes its password from the secret store (doc 14), never from a plain setting. A setting may tighten these rules and never loosen them.

Default-line rule: an existing install never moves to a new major on upgrade of Bazaar. The move is the owner's decision (section 10.3). A new install takes `newest`.

## 16. Testing (doc 34 extension, PLANNED)

- Matrix: every supported line (newest and stable) runs the full data test suite of doc 04 against real database binaries. Doc 04 says tests run against PostgreSQL 18 with pgvector; under this doc they run against each supported line.
- Beta track: the day-0 job (5.4) runs the same matrix on the upstream beta.
- Fault tests: kill the database child mid-transaction, kill the host mid-turn (doc 03 kill test), occupy the chosen port, fill the data volume, corrupt a page and confirm refusal to start, mismatch the data line and confirm the refusal in section 6.6.
- Tree kill: start the host with a database child, kill the host, confirm no `postgres` process remains (Windows Job Object and Linux parent-death signal).
- Move drill: the procedure in section 10.3 runs in CI against a seeded fixture (GC rows, vector rows) and must end with the consistency checks passing, and a rollback drill must restore the pre-move state exactly.
- Licence scan and manifest validation run on every dep package build and fail the build on a verdict or tag error.
- Contract tests for the health probes (doc 46) run per dep.

## 17. Relations to existing docs: conflicts (flagged, not silently resolved)

These conflict with the 2026-11-13 decisions. The owner decision governs, and each doc needs an amendment. None is changed in this doc.

1. **doc 03, section "NUC acceptance checklist", line 146.** Says PostgreSQL 18 "runs as a service with pgvector and survives reboot". Conflicts with D5 (bundled, hidden, supervised child process). Amend to the child-process model in section 6.2.
2. **doc 03, line 23, and doc 04, lines 10 and 87.** Name PostgreSQL 18 as the only line. Conflicts with D2 and D4 (two lines, newest and stable). Amend to lines and roles (section 5.3).
3. **doc 04, line 111, and doc 03, line 162.** Say pg_search bundling needs counsel. Consistent with section 13.2. This doc adds that the Windows build also excludes it through the OSI rule (C23), which doc 04 does not state.
4. **BAZAAR-COMPONENTS.md, section 2.** Uses "component" and a fixed `kind` list with no `dependency` value. The brief uses "module". Section 8.1 proposes `kind: dependency`. Term and kind need one answer (Q8).
5. **CLAUDE.md, 2026-10-25 licence decision, and NOTICE.** Apache-2.0 for Bazaar.Sdk and Bazaar.Contracts. The 2026-11-13 decision says AGPL across all repos. Settled 2026-11-13: AGPL-3.0-only for both packages; the csproj licence fields and the LICENSE files now match. CLAUDE.md line 14 still says Apache-2.0 (owner edit).
6. **CONTRIBUTING.md, around line 80.** DCO only. The brief adds a CLA for core code. Section 13.4 depends on this.
7. **Owner brief references.** Doc 41 exists only in the main checkout (branch claude/project-thread-b9omz8). Docs 46, 47 and 49 are not found in the main checkout or in this worktree. This doc links them by number and quotes the brief. Their content must be checked when they land, and the terms in sections 10, 11 and 13 may need changes.
8. **doc 37, distribution matrix.** Gives no dep rows. Expected once the install and build documents exist (section 7).
9. **doc 16 and doc 20, runtimes.** Golden image and engine adapter docs do not yet list runtime deps. Section 4 classifies them as `runtime` deps baked into images. Those docs need the same classification.

## 18. Open questions

Each OPEN item has options and the default the design would use until the owner decides, per the configurability rule.

- **Q1. Windows PostgreSQL binaries: source of truth. DECIDED (owner, 2026-11-16).** Both paths. (b) Ship pinned upstream binary archives first, verified by SHA-256 and by the upstream signature where published (fastest; the install path). (a) Build from source in CI and sign (most control; needs a Windows toolchain in CI). The owner asked that the source-compile pipeline for PostgreSQL 18 and 19 plus pgvector, signed, be coded now, not later. Both paths are built in parallel, not one after the other; path (b) is what ships first to the install path.
- **Q2. Bring-your-own database. DECIDED (owner, 2026-11-16): option (b).** PostgreSQL is bundled by default. An external database is a hidden advanced or headless setting (`deps.postgresql.external`). It never appears in the install wizard, never installs anything, and uses the same health contract. Doc 45 open question 2 carries the same answer.
- **Q3. .NET runtime as its own record.** (a) A registry record `host-runtime` with `embedded: true`, updated with server releases. (b) No record; the server version carries it. Default: (a), so the module manager can show it.
- **Q4. LTSC channel and the stable line. DECIDED (owner, 2026-11-16): (a).** LTSC pins one stable line and receives security patches only. This is a deliberate, documented exception to D4. Every other channel keeps the no-parking rule.
- **Q5. Meaning of "stable".** This doc reads "stable" as the previous major line, still supported upstream and fully tested by Bazaar. (a) Confirm. (b) "Stable" means something else (for example an upstream-designated stable release). Default: (a).
- **Q6. Data upgrade method for a major move.** (a) `pg_upgrade` with the snapshot as rollback. (b) Dump and restore. (c) Logical replication to a new line. Default: (a) for speed, with (b) as the fallback when `pg_upgrade` preflight fails, and both recorded in the audit trail.
- **Q7. Module exception for deps. DECIDED (owner, 2026-11-16): the exception covers Deps.** Counsel still reviews the wording before public release.
- **Q8. Term and kind.** One word for the unit (module or component), and whether `dependency` is a new `kind` value. Default: "module" in product text, `kind: dependency` added to the manifest.
- **Q9. NuGet visibility.** Is the read-only compile-time summary enough, or should compile-time packages become listed items? Default: summary only.
- **Q10. Mnemonic for Deps.** To be set in doc 41's mnemonic map. Default: a short mnemonic such as `deps`, assigned there.
- **Q11. Extension lines when the database line moves.** If pgvector has no artifact for the target line, options are: block the move (default), or keep the old line with a warning and a deadline. Default: block.
- **Q12. Beta availability for extensions.** Should pgvector and pg_search betas follow the same channel rule as the database, or be treated as separate candidates? Default: same rule, a candidate set is only installable when every required extension has a candidate artifact.
- **Q13. Snapshot retention after a major move.** Doc 33 sets retention for backups. Options: the pre-move snapshot kept for the doc 33 window (default), or kept until the owner confirms the new line for N days. Default: doc 33 window, with the owner's confirmation required before deletion.

## 19. Build plan (PLANNED, nothing built)

1. Manifest model: add `kind: dependency`, the dep fields, and the validator rules in section 8.4. Depends on the component manifest work in BAZAAR-COMPONENTS.md.
2. Child-process supervisor for hidden deps: start, heartbeat, restart with backoff, circuit breaker, Job Object and parent-death tree kill. Depends on doc 03 (host), doc 46 (incidents).
3. Database dep package for Windows and Linux, line 18 first, with the health probes of section 11 and the tests of section 16.
4. pgvector package per line, with the artifact rule of section 8.3.
5. Settings rows of section 15 in the registry.
6. Module manager Deps view and compatibility matrix (section 12). Depends on doc 41 and the client architecture (doc 27).
7. Line 19 package and the move procedure of section 10.3, once PostgreSQL 19 is GA and the owner approves the move.
8. Licence scan and notice generation (section 13), with doc 47.
9. Install and Build-from-source documents (section 7), and their rows in doc 37.

Each step ships with its tests, as in every Bazaar work package.
