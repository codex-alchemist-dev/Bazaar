# Backup, Disaster Recovery and Export

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 6
Depends on: 01-gc-data-model.md, 03-server-host-and-providers.md, 04-postgres-schema-and-migrations.md, 07-soul-system.md, 08-memory-system.md, 14-identity-service-and-passport.md, 15-security-taint-and-approvals.md, 16-agent-vms-and-environments.md, 17-coding-agent-harness.md, 18-vault.md · Used by: 32-remote-access-auth-and-privacy.md, 34-testing-strategy.md

## Purpose
Defines what an instance must recover after losing a disk, a host or a credential, what is recreated instead of restored, and how an instance or a Soul moves to another host. It makes company state recoverable without choosing where the owner keeps copies.

## Decided inputs
- Backup target is the operator's choice, documented, with hooks; Bazaar does not prescribe one (drafting assignment, 2026-10-25).
- GCs are append-only and never purged. Each GC has `gc_event`, `gc_message` and `gc_message_version` tables with a full copy per version (DECISIONS-LOG round 1, C09, RESOLVED).
- Vault: Markdown in a git repo is the source of truth; PostgreSQL only indexes it. Almost every durable written artifact lives there, including each agent's persistent memory (DECISIONS-LOG round 11, C38, owner statement 2026-10-25). PostgreSQL holds the GC log, structured state (tasks, usage, scores, presence) and indexes.
- Two VMs per agent (Windows and Linux), differencing disks off one golden image (owner, 2026-10-24; DECISIONS-LOG round 1, C03). Soul data lives host-side, outside the VM disk (`Bazaar.Soul.md` §2, CHANGED 2026-10-24). Soul Passport lives outside the VM disk (`Bazaar.Soul.md` §1).
- The per-agent mounted folder holds metadata plus a session-cookie profile, detached on hard taint (DECISIONS-LOG round 2, C02, RESOLVED).
- Erasure: personal fields are per-person encrypted payloads from day 1; erasure destroys the key and appends a tombstone; backup retention must equal the erasure window (round 2, C01, RESOLVED). Legal sufficiency needs counsel.
- Identity Service holds provider and GitHub App keys from the start; one server-side `ISecretStore` is owned by `14`; config holds bootstrap references only (round 2, C05, RESOLVED).
- Server is OS-agnostic; Windows is the first host; OS-specific parts sit behind providers (`CLAUDE.md`).
- Migrations run by an explicit `migrate` command; the server only checks the schema version at startup and refuses on mismatch (round 11, C44, RESOLVED).
- GC fan-out uses Postgres NOTIFY. GC log uses hash partitions by `gc_id` from day 1, with a configurable count (round 1, C10, and round 12, RESOLVED).
- Home host accepts no inbound connections by default (round 8, C30, RESOLVED). Offsite shipping is therefore outbound-only.
- Configurability rule (round 13): plain values and policy choices here are settings with safe defaults. Legal or privacy exposure (data leaving the install, retention) defaults to the most protective option and is marked needs counsel.

## Design
Everything below is [PROPOSED] unless tagged DECIDED.

**What is restored, recreated or escrowed**

| Component | Treatment | Method |
|---|---|---|
| PostgreSQL (GC log, structured state, reputation, Kanban, usage, Passport ciphertext, DEK table, audit) | Restore | Base backups plus WAL archive (point-in-time recovery). Nightly `pg_dump -Fc` as a logical copy only |
| Vault repo (all agent memory, decisions, Constitution, research) | Restore | Push to a private remote the operator controls, plus nightly `git bundle` through `IGitProvider`. Index rebuilt, not restored. Its RPO is the last push (`vault.push_cadence`, doc 18), not the WAL age (Q6) |
| Soul folders (host-side) | Restore | File snapshot in the same run as the database, with a consistency marker. Cookie profiles are excluded unless `security.backup.include_cookie_profiles` is true (doc 15, default false) |
| Golden parent disk per version in use | Restore, or rebuild | Offsite copy only if `backup.golden_parent_offsite` is true; otherwise recipe rebuild (`16`) |
| Child VM disks | Recreate | Not backed up by default (`backup.include_child_vm_disks`, false). Unpushed in-VM work is lost; push before rebase (`17`) |
| VM checkpoints | Not a backup | Short rollback aid only |
| Keys (section Keys) | Escrow | Offline sealed copies |
| Audit hash head | Restore | Also copied offsite when `backup.audit_head_offsite` is true (`15`) |
| Logs, raw usage (`gw_usage`, `05`/`23`), search indexes | Not backed up | Logs rotate; raw usage ages out; indexes (Postgres full-text, `halfvec`) rebuilt from the log and the Vault |
| Config | Restore | Holds bootstrap references only (`03`, `14`): the KEK and database credential by reference, never values |

**Operator hooks.** `IBackupTarget` (offsite store) and `IBackupEngine` (base and WAL) are providers. Optional pre-backup and post-backup commands let an operator run their own tools.

**PostgreSQL, Windows path.**
- `pg_basebackup` nightly (plain or tar) into a backup folder.
- `wal_level = replica`, `archive_mode = on`, `archive_timeout` from `backup.wal_archive_timeout` (15 min).
- `archive_command` calls a small Bazaar archiver (fsync, copy, size check, non-zero exit on any doubt), not `cmd copy`, to avoid quoting and silent-success failures.
- Offsite shipping of base sets and WAL by restic (Windows supported per secondary sources).
- `pg_dump -Fc` nightly for selective restore only; it cannot support point-in-time recovery (PostgreSQL docs, verified).
- Local retention: `backup.base_sets_kept` (2) newest base sets plus all WAL since the older one. Incremental base backups stay off until drilled.

**PostgreSQL, Linux path.** pgBackRest (Debian and Ubuntu documented; S3-compatible repositories verified) or WAL-G (Linux binaries). Selected by `IBackupEngine` on Linux hosts. Barman is not used: its Windows status is unclear.

**Keys.**

| Secret | Purpose | Custody |
|---|---|---|
| Repository password | Decrypts backup sets | Offline sealed copy only |
| KEK (Passport master key) | Unwraps per-subject DEKs (`14`) | Offline sealed copy held by owner; DPAPI on the host (bootstrap, `03`) |
| Provider and GitHub App keys | Held by the Identity Service (`14`) | Encrypted under the KEK; re-issued if the KEK is lost |

Losing the KEK means rotating every credential and losing unwrap for encrypted personal fields (`14`). Vault files are not encrypted under the KEK in this design (Q6).

**Objectives [PROPOSED].**
- RPO for PostgreSQL: `backup.offsite_rpo_target` (1 h), measured as the age of the newest WAL segment in the offsite store. A local-only archive does not count.
- Vault RPO: the age of the last successful push or bundle, set by `vault.push_cadence` (15 min, doc 18) and `backup.vault_bundle_hours` (24 h).
- RTO about 1 day for a full owner's PC rebuild, from first restore command to first agent turn.
- One agent VM: recreate from golden parent; target hours; unmeasured.

**Restore rules.**
1. Never restore in place. Restore into an empty data root or a new instance; refuse a non-empty target.
2. Prefer point-in-time recovery to the latest recoverable point over a base-only restore.
3. Rollback policy (open; C10 FOLLOW-UP, Q3). Restoring to time T discards GC entries after T and rewinds `gc.next_seq`. Clients may already have seen the discarded sequence numbers, so reusing them would break gap-free replay (`01`, `02`). Proposal:
   - Restore to a scratch instance first. Compare each GC head with every surviving source (WAL to latest, offsite audit head, client caches).
   - Replay recoverable entries; never drop them.
   - For an unrecoverable range, write a `system` entry in each affected GC recording the lost sequence range and restore time. Set `next_seq` above the highest sequence any surviving source saw. Do not reconstruct lost content.
   - Clients whose cursor is ahead get `stale_cursor` and resync (`02`).
   - Vault restores to the remote head, never an older commit.
4. Soul folders and database come from one backup run. If the consistency marker does not match, the agent starts quarantined.
5. A restored instance runs `migrate` only deliberately. Startup checks the schema version and refuses to run on a mismatch (`04`).

**Restore routes [PROPOSED, pending owner].** The owner starts a restore through three HTTP routes: `POST /restore/start`, `GET /restore/{restoreId}` and `POST /restore/{restoreId}/confirm-writes`. Only a principal of kind `owner` may call them. The bundle is named by file name only and resolved inside the operator's restore inbox directory (`Bazaar:Backup:Restore:InboxDirectory`); with no inbox, no wizard factory or no recovery-case source configured, the routes answer 503 `restore_unavailable`. One restore runs at a time per server (409 `restore_in_progress`). The passphrase travels only in the start body and is never logged or echoed. Answers carry fixed codes and step names only, never wizard text or paths. The restore rules above and doc 48 sections 6 and 7 are enforced by the wizard itself; the routes pass the owner's overwrite and write confirmations through unchanged.

**Encrypted data volume (doc 63).** The data root is an encrypted volume. Its container file is not a backup unit. Base backups, WAL archive and dumps are staged inside the volume and leave it only as encrypted bundles; the volume descriptor (ciphertext) is added to the recovery bundle.

**Erasure and backups.** Each subject's data key (DEK) is wrapped by the KEK and kept in a separate key table (`14`, `04`). Erasure destroys the wrapped DEK, purges embeddings and writes a tombstone (`08` §9, `14`). Backup retention equals the erasure window (DECIDED, round 2, C01). The window is `erasure.backup_window_days` (doc 04; placeholder 35 days; needs counsel; a shorter window is the more protective choice). Erasure is complete when the last backup set holding that DEK has expired; until then the gap is documented. Per-person encryption covers database personal fields only. Vault files and git history are not yet covered (Q6). Offsite retention settings below are capped so that the newest offsite snapshot stays inside the window (Conflict 8).

**Offsite store.** `backup.offsite_target` (default `none`): nothing leaves the install until the operator configures a target, and setup warns that RPO is local-only until then. Documented options: restic to any S3-compatible bucket (the example), restic to Backblaze B2 (2024-dated price, unverified for 2026), or a custom `IBackupTarget`. Restic's encryption is secondary-sourced.

**Instance export and migration.** Three artifacts, not interchangeable:

| Artifact | Contents | Use |
|---|---|---|
| Backup | Everything above, encrypted | Disaster recovery |
| Soul export (`07`) | Charter, preferences, skills; no Passport, Vault memory, reputation or VM disks | Sharing one Soul |
| Instance bundle | Base backup and WAL to cutover, the sealed Vault, Soul folders, golden parent references, sealed KEK, config without secret values, SHA-256 manifest | Moving to a new host |

Cutover: (1) drain turns (`03` shutdown) and stop VMs; (2) take a final base backup and verify it; (3) restore read-only on the new host and run drill checks; (4) fence the old instance by revoking GitHub App tokens and Passport leases and blocking egress; (5) switch; keep old disks until the drill passes. The advisory lock in `03` is per database and does not fence two hosts.

**Behaviour and edge cases.**
- An archive gap, missed base backup or stale Vault push raises an alert and turns the dashboard red.
- A full archive volume blocks WAL removal, so disk use is a monitored input (`backup.volume_warn_pct` 80, `backup.volume_red_pct` 95).
- Backup repositories hold Passport ciphertext and private Vault memory, and cookie profiles only if `security.backup.include_cookie_profiles` is true. Only the owner runs restores.
- Soul folders are snapshotted at a turn checkpoint, so the marker reflects a quiet point.

**Engine decision for Linux (2026-10-30, agent decision, reversible).** pgBackRest, not WAL-G. Reasons: its documented
Debian and Ubuntu path matches the Linux host target, it verifies and expires backup sets itself, and it supports
S3-compatible repositories (verified in the research note). WAL-G's Linux binaries are equally usable, but its docs were
read only through search summaries. Windows stays on `pg_basebackup` plus the Bazaar archiver: neither pgBackRest nor
WAL-G runs on Windows. The pgBackRest adapter is not implemented in this change; `IBackupEngine` is the seam.

**Implementation status (2026-10-30, Backup component, `src/Bazaar.Server.Backup`).**
- WP1 contracts (`Bazaar.Contracts.Backup`, now `Cdax.Backup` in `codex-alchemist-dev/Module.Backup`, doc 85 WP16): done. WP2 archiver: done with unit tests; the drill below used `cp`, so the
  Bazaar archiver is not yet exercised as a real `archive_command`. WP3 base backup, retention and sidecar: done with fake
  engines plus the real `pg_basebackup` engine path (run in the drill). WP4 offsite: restic adapter with fake process runner
  and policy validation; no live restic run yet. WP8 restore runner: done with unit tests; the drill checked the same settings
  by hand against real PostgreSQL 16 (150 of 200 rows at the target time). WP12 status card: not started (depends on doc 27
  client screens). WP13 drill runbook: `docs/runbooks/backup-restore-drill.md`.
- Not yet: the Windows drill on the owner's PC; the scheduled job and status persistence (component table migration);
  the Soul consistency marker (WP6) and the restore-time marker check.

### Settings

Keys are install-scoped; the operator changes them in the setup wizard or advanced settings (docs 27, 32), and every change is audited (`15`). Shipped defaults are the safe ones.

| Key | Type | Default | Scope (install/project/agent) | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `backup.offsite_target` | enum: none, restic_s3, restic_b2, directory, custom | none | install | operator | Yes (owner). Data leaves the install; needs counsel (processor terms) |
| `backup.offsite_restic_path` [PROPOSED] | string | restic | install | operator | Yes (owner). Runs a program on the host |
| `backup.offsite_repository` [PROPOSED] | string | (empty) | install | operator | Yes (owner). Names where data leaves the install |
| `backup.offsite_credentials_ref` [PROPOSED] | string (secret reference) | (empty) | install | operator | Yes (owner). Reference only, never the value |
| `backup.wal_archive_timeout` | duration | 15 min | install | operator | No |
| `backup.offsite_rpo_target` | duration | 1 h | install | operator | No; drill checks compare against it |
| `backup.base_sets_kept` | int | 2 | install | operator | No |
| `backup.offsite_keep_daily` | int | 14 | install | operator | No; daily plus weekly must fit the erasure window |
| `backup.offsite_keep_weekly` | int | 4 | install | operator | Yes (owner). Needs counsel. Owner's earlier 8 weeks (about 56 days) exceeds the 35-day placeholder, so 4 is the default |
| `backup.golden_parent_offsite` | bool | false | install | operator | Yes (owner). Data leaves the install; needs counsel |
| `backup.include_child_vm_disks` | bool | false | install | operator | Yes (owner). Child disks hold private work |
| `backup.audit_head_offsite` | bool | true | install | operator | No. Hash only, no content; counsel to confirm |
| `backup.vault_bundle_hours` | int | 24 | install | operator | No |
| `backup.drill_interval_days` | int | 90 | install | operator | No. The setup plan (`backups.drillIntervalDays`, default 30, 1 to 365) writes it on every apply, so a setup install holds the plan value, not 90 |
| `backup.check_interval_hours` | int | 24 | install | operator | No; WAL and Vault push age checks |
| `backup.volume_warn_pct` | int | 80 | install | operator | No |
| `backup.volume_red_pct` | int | 95 | install | operator | No |
| `backup.target` | string | empty (none) | install | operator | Setup (doc 45 step 8) records the operator's chosen location as `scheme:location` with scheme `file`, `s3`, `b2` or `custom` (no credentials; a secret reference only). A `file:` target needs no approval; any other scheme leaves the install, so it is held for owner approval (Tier 2). The key is the recorded choice: the offsite composition (`backup.offsite_*`) and the scheduler read it when built, so writing it starts no backup. [DECIDED 2026-11-20 as a configurable setting with the safest default] |
| `backup.no_target_acknowledged` | bool | false | install | operator | Setup writes true only for a plan with no target and an acknowledgement (doc 45, Open questions item 5); the apply audit row records it. Kodo keeps flagging the missing target while only this stands in for one. |

Referenced, owned elsewhere: `erasure.backup_window_days` (35, needs counsel, doc 04); `security.backup.include_cookie_profiles` (false, doc 15); `vault.push_cadence` (15 min, doc 18).

### Cookie profile exclusion [PROPOSED]

Status: [PROPOSED] (agent decision, 2026-11-18, implementation detail under the configurability rule; owner may reverse it). Governing setting: `security.backup.include_cookie_profiles` (default `false`, doc 15; needs counsel). The rules below apply when it is `false`. When it is `true`, cookie material follows the same path as the Passport ciphertext and the snapshot includes cookie files.

1. **Database level.** Cookie blobs in `IBrowserProfileStore` are already encrypted (doc 14, "Mounted folder"). [PROPOSED] They are sealed under a dedicated cookie key, separate from the DEK table and the KEK. When the setting is `false`, that cookie key is never included in a base backup, WAL archive, `pg_dump`, offsite upload, Vault bundle, or instance bundle. A restored database therefore holds cookie rows that cannot be opened. Account profiles are re-logged in by the owner or the broker after restore. Backups cannot skip rows, so exclusion is by key, not by row. This section documents the rule only; the key plumbing is a later work package and is not built by the change that adds this section.
2. **File level.** The predicate lives in the backup component (`BackupFileFilter`, `src/Bazaar.Server.Components.Backup`). When the setting is `false`, it excludes:
   - mounted cookie-profile files (`MountedFileKind.CookieProfile`) and canary decoys, which the mount names `canary-<id>.session.json` (doc 14, "Mounted folder"); the rule is any file whose name ends in `.session.json`. The mount writer must give every cookie-profile file that suffix; this naming rule is [PROPOSED] and not yet enforced in `MountedFolderWriter`;
   - any browser profile directory, identified by a directory name from a fixed list (`browser-profile`, `browser-profiles`, `chromium-profile`, `cookie-profiles`).
   The predicate applies to offsite directory uploads (`ResticBackupTarget.PutDirectoryAsync`, as restic `--exclude` patterns of the same rules) and to the Soul-folder snapshot (WP6, same run as the database), which calls the same filter to select files. Matching is case-insensitive. Only the owner may set the flag to `true`, because it is an owner-approved relaxation that needs counsel (doc 15).
3. **Setting wiring.** [PROPOSED] The flag is read at upload time, never at startup: each offsite upload asks `IBackupOffsiteOptions` (see "Offsite composition [PROPOSED]") for the current `security.backup.include_cookie_profiles` and builds its `BackupFileFilter` from that value. An operator change therefore applies to the next upload with no restart, and an upload already running keeps the value it started with. The `includeCookieProfiles` constructor parameter on `ResticBackupTarget` stays (default `false`) and is what the composition fills in.
4. **Restore.** Restores are owner-only (see above). With the setting `false`, the restored host has no cookie or browser profile files, and agents that need an account profile request a new login.

**Child processes are bounded.** `SystemProcessRunner` runs every backup tool (pg_basebackup, pg_verifybackup, pg_archivecleanup, restic) under a time limit (`Bazaar:Backup:Process:TimeoutSeconds`, default 6 hours) and keeps at most `Bazaar:Backup:Process:OutputMaxKib` (default 1024) of each output stream, cutting it with a marker while still draining the pipe. At the limit, or when the caller cancels, the whole process tree is killed. A timeout returns a typed result (`ProcessResult.TimedOut`, exit code -1) and callers fail with `ProcessFailedException.TimedOut`.

Tests: both values of the flag are covered in `tests/Bazaar.Server.Components.Backup.Tests` (predicate, file selection and restic arguments).

### Offsite composition [PROPOSED]

Status: [PROPOSED] (agent decision, 2026-11-18, implementation detail under the configurability rule; owner may reverse it). Before this section the offsite path existed only as an adapter (`ResticBackupTarget`) that nothing constructed. These rules compose it. Governing setting: `backup.offsite_target` (default `none`; nothing leaves the install until an operator configures a target).

1. **Policy abstraction.** The backup project defines `IBackupOffsiteOptions`, which returns one immutable `BackupOffsiteSettings` snapshot per call: target kind (`none`, `restic_s3`, `restic_b2`, `directory`, `custom`), restic executable path, repository, credentials reference and `IncludeCookieProfiles`. It is read per upload. The default implementation (used when the host supplies none) returns `none`. The host implements it over `ISettingStore`, so the backup project holds no settings code of its own beyond the key definitions.
2. **Settings keys.** `backup.offsite_target` is in the table above. Three more keys carry the restic details, all install scope, operator-changed, owner approval (Tier 2) because data leaves the install: `backup.offsite_restic_path` (string, default `restic`), `backup.offsite_repository` (string, default empty; for example `s3:https://s3.example.com/bucket` or `b2:bucket:path`), `backup.offsite_credentials_ref` (string, default empty). Wire form of the target enum follows the settings registry (`restic_s3`, `restic_b2`). A restic target with an empty repository is a failed upload, not a silent skip.
3. **Credentials.** The restic repository password and the S3 or B2 keys are never settings values and never arguments. `backup.offsite_credentials_ref` holds only a reference. The reference resolves to text of `NAME=value` lines (blank lines and `#` comments ignored), and only these names are accepted: `RESTIC_PASSWORD`, `RESTIC_PASSWORD_FILE`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AWS_DEFAULT_REGION`, `B2_ACCOUNT_ID`, `B2_ACCOUNT_KEY`. They reach restic as environment variables (see the Keys table: the repository password stays in the offline sealed copy as well). The target form is a `secret://bazaar/backup/offsite` reference resolved by the secret store (doc 14), the form doc 45 section 1.6 requires for non-bootstrap secrets. Until the host has a resolver for that scheme, the bootstrap families (`env:`, `file:`, `dpapi:`, `systemd-creds:`) resolve through `ISecretResolver` as a stopgap. An unresolvable reference fails the upload with an error that names the reference and never a value. Doc 45's setup plan carries only `backups.target`; the onboarding wizard step that fills these keys belongs to the onboarding thread.
4. **Target composition.** `IBackupTargetResolver` (backup project) turns the current options into an `IBackupTarget` for one upload: `restic_s3` and `restic_b2` build a `ResticBackupTarget` with the live cookie flag and the resolved environment; `none` returns `NoOpBackupTarget` (name `none`, uploads nothing, lists nothing); `custom` returns the `IBackupTarget` the operator registered as a keyed service with key `custom`, and fails the upload when there is none. Because the setting is read live, the target is chosen per upload, not once at startup.
5. **Upload after backup.** After a base backup succeeds and retention has run, `BaseBackupJob` uploads the finished set directory through `IBackupTarget.PutDirectoryAsync` with tags `bazaar`, `base-backup` and `set-<setId>`. A target named `none` is skipped with no run record, because a run record would read as a shipped copy. Otherwise the upload is recorded as its own `BackupKind.Offsite` run in `IBackupRunLog` (Running, then Succeeded with the snapshot id in `Detail`, or Failed with the exception type and message).
6. **Failure and retry.** Doc 33 sets no retry rule, so: up to 3 attempts per backup run with a fixed delay between attempts (default 30 s; `Bazaar:Backup:Base:OffsiteRetryDelay`), then one Failed Offsite run. The local set is never deleted or changed by an upload failure, and the base-backup run keeps its own Succeeded state. The next scheduled backup is the next chance; an earlier set that was never uploaded is not re-sent yet (open point). Cancellation is not retried.
7. **Tests.** `tests/Bazaar.Server.Components.Backup.Tests`: `none` uploads nothing; a restic target is called after a base backup; flipping the cookie flag between two uploads changes the restic `--exclude` arguments; an upload failure keeps the local set and is recorded.

8. **Provider modules [PROPOSED, 2026-11-29, coordinator audit P2 #7].** The offsite targets and the base-backup engine are provider modules on the backup contracts in `Cdax.Backup` (`IBackupTarget`, `IBackupEngine`; external/Module.Backup), not code inside the backup component. Each provider module ships its own `ComponentManifest` and registers its implementation in DI; the backup component depends on none of them:
   - `Bazaar.Server.Components.Backup.Restic` serves `restic_s3` and `restic_b2` (`IBackupTargetProvider`). It owns the restic CLI, the restic exclude arguments and the `NAME=value` credentials parser.
   - `Bazaar.Server.Components.Backup.PgBasebackup` provides `IBackupEngine` through `pg_basebackup` and `pg_verifybackup`. It is the only backup module that uses the Postgres connection string.
   - `Bazaar.Server.Components.Backup.DirectoryTarget` serves `directory` (`IBackupTargetProvider`). It copies a finished set into `backup.offsite_directory` (a local or mounted folder) as one snapshot per upload, applies the same cookie-profile rules as restic, and writes a snapshot sidecar so `ListAsync` can read it back. Setting `backup.offsite_directory` (string, default empty, install scope, operator, Tier 2) is the folder; an empty value fails the upload, like an empty restic repository.
   - The shared seam is `IBackupTargetProvider` (one per setting kind, `CreateAsync(settings, credentials, ct)`), in `Bazaar.Server.Components.Backup.Abstractions`. `BackupTargetResolver` (backup component) handles `none` and `custom` itself and dispatches every other kind to the matching provider. No installed provider for a configured kind fails the upload with the kind name.
   - A provider module that is not installed leaves its kind unavailable; `none` still works with no provider installed.

### Durable run log [PROPOSED, 2026-12-10, owner pending]
`IBackupRunLog` (status card and alerts read it) was process-local, so every restart forgot the history, including which sets were uploaded. It gets its own provider module, `Bazaar.Server.Components.Backup.Postgres` (manifest id `backup-postgres`, kind Provider, no dependency), with one table `backup_run` in the `backup` migration namespace: `run_id` (uuid primary key), `kind`, `state`, `started_at`, `finished_at`, `bytes`, `set_id`, `detail`, all copied from `BackupRun`. `Record` is an upsert by `run_id`, so a run is written once as Running and again when it ends. `Recent(n)` reads the newest `n` by `started_at`. The provider replaces the in-memory log whichever registers first. With no database the component keeps a stand-in that refuses to record and reads nothing, and the health part `backup:run-log` names the missing database (the 2026-12-06 rule for stores, doc 51), so no history is ever kept only in memory. The in-memory class stays as a test fake. The log holds no secrets: `detail` carries a snapshot id or an exception type, never a credential or a path outside the sets root.

### Local instance bundle and the `instance` host commands [PROPOSED, 2026-12-10, owner approval pending]

Status: [PROPOSED] (agent decision under the configurability rule; changes no DECIDED line; the owner may reverse it). Why: the restore wizard (doc 48 section 6) is contract only today, because ten of its ports have no production implementation, so a fresh install has no restore path at all. A drill on a clean managed Linux install (2026-12-10) also found that a logical dump cannot stand in for it: a fresh cluster has a new system identifier, and the data volume guard (doc 63 section 5) refuses it with `data_volume_identity_mismatch` by design. Only a physical base set keeps the identifier. This section is the smallest restore that is honest about that, for the single-host managed install. It does not replace the wizard.

1. **Module.** `Bazaar.Server.InstanceBundle` (manifest id `instance-bundle`, kind Feature, off the serving path) contributes the host subcommand `instance` (BAZAAR-COMPONENTS section 3.3). It depends on the backup component for the base-set engine and the restore runner, and on nothing in the host. It runs only in Managed database mode; an External database is the operator's to back up (doc 42 section 6.8).
2. **`instance backup --to <folder>`.** The host may be running. The command takes, in one folder that must not exist yet: a base set of the managed cluster (`pg_basebackup` with streamed WAL, verified with `pg_verifybackup`, the password passed in `PGPASSWORD`, never in an argument); a copy of the data root files that are not in the database and not derived (everything except `pg/`, `logs/`, `backups/`, `vault-mount/` (the running plaintext mount), `ops/`, `kodo/` and the cache folders; the sealed Vault under `sealed/` is part of the copy, without its OS lock files; the last two hold the rewritten status files of doc 58), which includes the sealed superuser password file and the data volume marker; the boot root's volume descriptor and configuration (ciphertext and references only); and `manifest.json` with the SHA-256 and size of every file, the PostgreSQL major, the system identifier and the time. Each part is written before the manifest, so a folder with no manifest is not a bundle. **The KEK is never in the bundle.** It stays in the operator's offline sealed copy (Keys, above); losing it still means rotating every credential.
3. **`instance restore --from <folder> --kek <keys folder>`.** The host must be stopped. The target data root and boot root must be empty (restore rule 1; a populated target is refused, never overwritten). Steps, each audited to the restore log with a restore id and no secrets: verify the manifest and every checksum before writing anything; refuse a PostgreSQL major that differs; restore the data root files (the sealed Vault with them) and boot root files; install the KEK from `--kek` (copied into the boot root keys folder, mode 0600); restore the base set with the restore runner in `BaseOnly` mode (point-in-time recovery needs the WAL archive, see 5). It never starts the host. The first start runs the normal guard: the marker's system identifier matches the restored cluster, so the host comes up with the restored state, or refuses with the guard's own code.
4. **Not in this section.** Owner recovery quorum, the biometric check and the read-only-until-confirmed step of the wizard are not performed by this command; the operator running it on the host is already the root of trust for the data root, and the command refuses to run without that access. Soul folders and golden images (doc 33 table) have no stores in a managed install yet and are not in the bundle. Offsite shipping of the bundle folder is the operator's (the `directory` and restic targets take a folder).
5. **Open.** Write-ahead log archiving is not configured on the managed cluster (no `archive_mode`, no `archive_command`), so there is no point-in-time recovery and the recovery point is the time of the last bundle. Nothing enables the scheduled base backup job on a fresh install either (`Bazaar:Backup:Base:Enabled` is opt-in); the owner decides whether a managed install enables it by default and where its sets go (a folder inside the data root does not survive losing the disk).
6. **Test.** `scripts/drill/backup-restore-drill.sh` is the release gate: clean install, state (a chat message, a board card, a sealed Vault file), `instance backup`, destroy the data root and the boot root, `instance restore` with the escrowed KEK, start, verify every piece including the sealed password and the data encryption key table, restart, verify again. A unit test suite covers the manifest, refusals and the argument lists.

### Live WAL archive, offsite run and instance export [PROPOSED, 2026-12-12, owner approval pending]

Status: [PROPOSED] (agent decision under the configurability rule; changes no DECIDED line; the owner may reverse it). It closes the three "not yet" items of the local instance bundle section: no write-ahead log (WAL) archive on the managed cluster, no live restic run, and no export for a move to a new host. Every part is off until the operator turns it on, and no default is chosen for the owner's open questions (schedule, offsite location).

1. **WAL archive command.** Module `Bazaar.Server.InstanceBundle.WalArchive` (manifest id `wal-archive`, kind Feature, no dependency) contributes the host subcommand `wal-archive --source <path> --name <file> --to <archive folder>`. It calls `WalArchiver` (fsync, SHA-256 check, no overwrite, non-zero exit on any doubt), so PostgreSQL keeps the segment and retries when the archive is full or unwritable. The command is the cluster's `archive_command`; it reads no database and no secret. `wal-archive status --to <folder>` prints the count and newest segment name.
2. **Cluster settings.** The managed cluster takes extra server settings from `Bazaar:Database:ServerSettings` (a name-to-value map passed as `-c name=value` when the host starts PostgreSQL; names are checked against `[a-z_.]+` and a short allow-list: `archive_mode`, `archive_command`, `archive_timeout`, `wal_level`). Nothing else is passed, so the map is not a way to inject arbitrary server arguments. Defaults: the map is empty, so a fresh install archives nothing (the shipped default stays as in the previous section, item 5). The install script option `--wal-archive <folder>` (Linux; the Windows script is not changed) and the drill set `archive_mode=on`, `archive_timeout` from `backup.wal_archive_timeout` and an `archive_command` that runs the host's `wal-archive` subcommand. Enabling `archive_mode` needs one restart of the cluster, which the install script performs before the host serves. The archive folder must be outside the data root's `pg` folder and, for disaster recovery, on another disk.
3. **Point-in-time restore and recovery to the end.** `RestoreRequest` gains `RecoverToEnd` (default false): with a restore command and no target time, recovery replays every archived segment and promotes. `instance restore --from <bundle> --kek <keys> [--wal <archive folder>] [--target-time <UTC ISO 8601>]` writes the restore command from `--wal` (or from the bundle's own `wal` folder when it has one), and the target time when given. Without `--wal` and without a bundled `wal` folder the restore is base-only, as before. The restore writes `archive_mode = off` into the restored cluster's `postgresql.auto.conf`, but a server setting from `Bazaar:Database:ServerSettings` overrides it, so an operator who restores onto a host configured to archive must point that host at a new archive folder (a second timeline in the old archive is refused by the archiver, never overwritten).
4. **Offsite run.** Module `Bazaar.Server.InstanceBundle.Offsite` (manifest id `instance-offsite`, kind Feature) contributes the host subcommand `offsite push --from <folder> [--tag <t>]...`, `offsite pull --snapshot <id|latest> --to <new folder>` and `offsite list`. It reads the same keys as the offsite composition (`Bazaar:Backup:Offsite:Target` as `restic_s3`, `restic_b2` or `directory`, `Repository`, `CredentialsRef`, `ResticPath`), builds the target through `IBackupTargetProvider`, and refuses with one line when the target is `none` or incomplete (nothing leaves the install by default; a non-`file` target is owner-approved at setup as the settings table says). Credentials resolve from the `file:` and `env:` families only (the command runs before the service graph, so it has no secret resolver); the restic password never appears in an argument or a log line. The restic target now creates its repository on first use (`restic cat config`, then `restic init`), because a first live run showed that `restic backup` alone fails on an empty repository. `pull` restores a snapshot into an empty folder and prints the restored folder; `instance restore` verifies the manifest and every checksum of a pulled bundle before it writes anything. Offsite retention (`backup.offsite_keep_daily`, `backup.offsite_keep_weekly`) is applied with `restic forget` after a push when the settings are present; the erasure-window cap is checked by the settings validation, not here. `push` of a bundle folder and of a WAL archive folder are two snapshots with tags `bazaar`, `instance-bundle` or `wal-archive`; the RPO is the age of the newest `wal-archive` snapshot's newest segment (the offsite RPO target above).
5. **Instance export.** `instance export --to <new folder> [--wal <archive folder>]` is `instance backup` plus the cutover tail of doc 33 "Instance export and migration" step 2: after the base set it forces a segment switch (`pg_switch_wal()` over the host's own connection, password in `PGPASSWORD`), waits until `pg_stat_archiver` shows that segment archived (bounded, default 60 s, then refuses), and copies the archive folder into `<bundle>/wal`. The bundle format does not change: the manifest simply lists the `wal/` files (a separate kind field would change the abstractions API for no gain). Importing is `instance restore` of that folder: with a bundled `wal` folder it recovers to the end of the archive. The KEK still never travels in the bundle; moving it is the sealed export of the Keys section, a separate owner-held step. Cutover steps 1 (drain), 3 (read-only verify on the new host) and 4 (fencing the old instance) are not performed by this command and are listed in its output as the operator's remaining steps; fencing has no implementation yet.
6. **Drill.** `scripts/drill/backup-restore-drill.sh` gains three checks on the same clean install: with the WAL archive on, rows written after the bundle and before a recorded time survive a restore to that time and rows written after it do not; an `instance export` imported on an empty root restores every row written before the export; and a restic push of the bundle and the WAL archive to a local restic repository, pulled back and restored, gives the same fingerprint. The local restic repository stands in for an S3 bucket (restic's `local` backend; the S3 and B2 backends differ only in the repository string and credentials, so they are not exercised by the drill; the S3 path is exercised by the unit-test run against an S3 stub, see "Offsite backends" below).
7. **Not in this section.** Scheduling any of it, a default archive folder, a default offsite location, WAL archiving on Windows (unverified, risk 4 below), pgBackRest, golden images and Soul folders in the bundle, and cutover fencing.

### Offsite backends (S3-compatible, B2), WAL retention and the Windows archive command [PROPOSED, 2026-12-12, owner approval pending]

Status: [PROPOSED] (agent decision under the configurability rule; changes no DECIDED line). It follows the section above and closes three of its "not in this section" items: the S3 and B2 backends were never run for real, offsite WAL had no retention, and Windows had no archive command. Everything stays off until the operator sets it; no default is chosen for the owner's open questions (schedule, offsite location).

1. **Backends.** `restic_s3` serves AWS S3 and any S3-compatible store (MinIO, Cloudflare R2, Wasabi, Backblaze's S3 endpoint); `restic_b2` serves Backblaze B2 through its native API. The repository string is restic's own: `s3:https://<endpoint>/<bucket>[/<prefix>]` (or `s3:<endpoint>/<bucket>`, https assumed) and `b2:<bucket>:<path>`. `OffsiteRepositoryRules` (in `Bazaar.Server.Components.Backup.Restic`) checks it before any restic process starts: the right prefix for the kind, a bucket and an endpoint, no credentials inside the string, a B2 bucket of letters, digits and hyphens, and plain `http://` only for a loopback endpoint (a local MinIO), so a key never crosses the network in clear. A restic `local` repository (an absolute path, or `local:` and a path) is accepted for either kind as an offline stand-in; the drill and the tests use one, and it skips the endpoint and key rules. A refusal is one line that names the setting and never repeats the repository or a key.
2. **Credentials.** When the operator names a credentials reference (`file:` or `env:` in the `offsite` command, any secret family in the running host), its text must carry a repository password (`RESTIC_PASSWORD` or `RESTIC_PASSWORD_FILE`) and the kind's key pair: `AWS_ACCESS_KEY_ID` and `AWS_SECRET_ACCESS_KEY` for S3 (optional `AWS_DEFAULT_REGION`), `B2_ACCOUNT_ID` and `B2_ACCOUNT_KEY` for B2. The other kind's keys do not count. With no reference, restic reads the process environment itself (an instance role, for example) and nothing is checked. The allow-list of names in the credentials parser does not change.
3. **Offsite WAL retention.** `Bazaar:Backup:Offsite:WalKeepLast` (unset by default, meaning keep every WAL snapshot). When set to N of at least 1, a `offsite push --kind wal` forgets all but the newest N `wal-archive` snapshots and prunes them. Why this is safe: Bazaar never prunes the local archive folder, so each WAL snapshot is the whole folder at that time, and the newest snapshot holds every segment an older one holds; older snapshots are only history. A value below 1 is ignored, so the stream cannot be emptied by a typo. Pruning old segments out of the local archive folder is not built (it needs the oldest kept base set's start segment, which only a restore-aware pass can know); until then the archive and its snapshots grow, and the operator watches the volume. Bundle retention stays `KeepDaily` and `KeepWeekly`, applied to bundle snapshots only.
4. **Windows archive command.** `WalArchiveCommandLine.ForWindows` builds the `archive_command` for a Windows host: PostgreSQL runs it through `cmd.exe /c`, which strips the first and last quote of a line that starts with a quote and holds more, so every path is double-quoted and the whole line gets one extra pair: `""<dotnet or host exe>" "<Bazaar.Server.Host.dll>" wal-archive --source "%p" --name "%f" --to "<archive folder>""`. Paths holding a quote, a percent sign or a line break are refused (a percent sign is a PostgreSQL placeholder). `install-windows.ps1 -WalArchive <folder>` sets the same three server settings as the Linux `--wal-archive` option, from that string. `ForUnix` builds the Unix form and quotes only what needs it. The archive folder belongs on another disk. **Not verified on a Windows host**: the unit tests pin the string; a real `archive_command` run under the service account is still the risk listed under Conflicts item 4.
5. **Tests.** Unit tests cover the repository and credential rules, the provider's environment hand-off, `WalKeepLast` (applied, and ignored at 0) and both command lines. A real restic run against an S3 endpoint (bundle push, two WAL pushes with keep-last 1, list, pull, content check, no secret in the output) runs when `BAZAAR_TEST_S3_ENDPOINT`, `BAZAAR_TEST_S3_BUCKET`, `BAZAAR_TEST_S3_KEY` and `BAZAAR_TEST_S3_SECRET` name a loopback MinIO or any S3 stub with an existing bucket; otherwise it skips. It was run against the moto S3 server. B2 is covered by the fake process runner only: there is no local B2 stand-in, so a first live B2 run is the operator's smoke test (`offsite push`, then `offsite list`).
6. **Still not here.** Scheduling, a default offsite location, local archive pruning, cutover fencing and a live B2 run.

## Testing
- Real PostgreSQL 18: base backup, write rows, archive, point-in-time restore to a timestamp; GC row counts and max seq per GC match.
- Archiver: reports failure when the target is full or unwritable; PostgreSQL keeps the WAL.
- Restore refuses a non-empty target. Restored server refuses to start on a schema mismatch. Rollback writes a recovery entry and `next_seq` clears the highest seen; clients get `stale_cursor`.
- Settings validation refuses offsite retention that exceeds `erasure.backup_window_days`.
- Vault: bundle and push restore to the remote head; private memory notes are present and no older commit is restored.
- Erasure: after window expiry, an old snapshot's ciphertext and its DEK are unreadable; before it, the gap is asserted and documented.
- KEK export round trip; wrong passphrase rejected; real DPAPI on the owner's PC (`Category=Windows-host`).
- Instance bundle digest mismatch refused; old instance holds no leases after cutover.
- Avalonia.Headless: stale RPO shows red.

**Drill checklist (quarterly, `backup.drill_interval_days`).**
1. Restore latest base plus WAL to a scratch host; counts match at a fixed timestamp.
2. Newest offsite WAL age is within RPO; last Vault push is within Vault RPO.
3. `pg_restore` a dump; run a `halfvec` similarity query on a rebuilt index.
4. Recreate one agent VM from the golden parent; reattach its Soul folder; start it.
5. Decrypt one Passport item using the offline KEK copy, not the server's.
6. Record elapsed times and byte sizes.
7. Confirm restore works with offsite credentials alone and with the repository password on a clean machine.

## Work packages
1. Backup contracts and status records in `Bazaar.Contracts`; `IBackupTarget`, `IBackupEngine`. Depends on `03`.
2. Archiver helper with fsync and verify; real-Postgres tests. Depends on 1.
3. Base backup job, retention and status. Depends on 1 and `04` WP2.
4. Offsite shipper: restic adapter, fake target. Depends on 3.
5. Vault remote push and bundle through `IGitProvider`. Depends on the `18` writer.
6. Soul folder snapshot with consistency marker. Depends on `16`.
7. KEK sealed export and import; DPAPI provider. Depends on `14` WP3.
8. Restore runner: empty target, PITR target, schema check. Depends on 3, 4.
9. Rollback recovery entry and sequence floor in the GC writer. Depends on `04` WP4.
10. Separate DEK table with window expiry. Depends on `04` migration 1, `08` §9, `14` WP4.
11. Instance bundle export and import; cutover fencing. Depends on 5, 6, 7, 8.
12. Backup status card. Depends on 3 and `27`.
13. Drill runbook (documentation only). No code dependency.

## Conflicts
1. **DPAPI machine scope vs new-host recovery** (DECISIONS-LOG round 12: still open). `14` binds the KEK to the host, which protects a copied disk. Migration and rebuild on new hardware need the KEK elsewhere. A sealed export creates a second copy of the master key. Owner decision (Q1).
2. **Erasure beyond the database** (C38 FOLLOW-UP; C01 applied to database fields only). Vault files and git history keep personal memory after key destruction. Legal sufficiency is open (`Server.md` Q17). `08` §9 must replace "until expiry" with the window, and the `04` placeholder of 35 days must be confirmed by counsel.
3. **Rollback vs append-only and gap-free sequence** (C10 FOLLOW-UP). `04` treats an older restore as an incident; `01` and `02` require gap-free sequence. The policy above is a [PROPOSED] exception: `01` and `04` must record it.
4. **Windows backup unverified (largest risk).** `pg_basebackup` and `archive_command` under the service account are unverified; the PostgreSQL Windows page returned 404; pgBackRest and WAL-G are not Windows-supported. Hyper-V checkpoint and export behaviour is unverified (Microsoft pages returned 404).
5. **Soul Marketplace status.** `Bazaar.md` calls its nature DECIDED; `Bazaar.Soul.md` and `07` say PROPOSED. The Soul export is needed only if it is in v1 (`07` Q2).
6. **Third-party copies of personal data.** Offsite stores hold encrypted Passport data and private Vault memory. Processor terms and cross-border transfer need counsel for multi-person installs (`Bazaar.Server.md` §17).
7. **Second Soul mount** (`16` Q2). C02 keeps it as an explicit exception; snapshot scope depends on the answer.
8. **Offsite retention vs erasure window** (new, from the owner's recommended restic default of 14 daily and 8 weekly, about 56 days). That exceeds the 35-day placeholder in `04`. This pass caps the default at 4 weekly; counsel must confirm the window before any longer setting is allowed.

### PostgreSQL major upgrade, 18 to 19 [PROPOSED]

Status: PROPOSED, owner name pending. PostgreSQL 19.0 is GA (2026-11-19); 18 and 19 are both supported and both tested in CI (doc 04, doc 42 "PG 18 and PG 19 are two versions of one module"). New installs default to 19 where the platform bundle exists (Compose on Linux today; the Windows bundle follows once EDB publishes a 19 zip, watched by `pg19-edb-watch.yml`). Otherwise the operator sets the major.

Upgrading an existing install is never silent. Order: (1) take a full backup and run the restore drill from this doc; (2) stop the server; (3) either dump and restore into a new 19 data directory (`pg_dump` on 18, `pg_restore` on 19; this is the path `bazaar db upgrade` and `scripts/ci/pg-upgrade-dump-restore.sh` test), or run `pg_upgrade` with both binary sets (faster for large databases; reindex pgvector HNSW indexes if the tool asks); (4) start the server on 19 (set `Bazaar:Database:Major` to 19; `db upgrade` has already moved the cluster's system identifier in the data volume marker, doc 63 section 5 "A major upgrade moves the recorded system identifier" [PROPOSED]) and run the migrations (a no-op on an already migrated schema); (5) keep the 18 data directory until the first backup on 19 verifies. Rollback is the untouched 18 directory, reached with `bazaar db rollback --to 18 --confirm` (doc 42 section 10.3, PROPOSED): it takes a verified dump of the 19 cluster first, because writes made on 19 are not in the 18 directory, then moves the data volume marker back. Proven end to end on a clean managed Linux install by `scripts/drill/pg-upgrade-drill.sh` (runbook `docs/runbooks/pg-upgrade-drill.md`); the Windows 19 bundle is not published, so Windows is not drilled. `bazaar db upgrade --to N` does wrap `pg_upgrade` (verified `pg_dump` as the restore point, `--check`, then a copy-mode run, so the old directory stays intact). Open: the shipped default for the Windows bundle.

## Questions for the owner
1. KEK portability (Conflict 1). The sealed export is a second copy of the master key, so this is a key-custody call. Recommended: passphrase-sealed export for migration only; DPAPI stays the everyday provider.
2. KEK holders. Key custody. Recommended: one sealed copy held by you; optional second holder named by you.
3. Rollback policy (C10 FOLLOW-UP; still PROPOSED per DECISIONS-LOG round 13). It changes sequence semantics, so one answer is needed. Recommended: point-in-time recovery to the last recoverable point; unrecoverable ranges recorded, never reconstructed.
4. Migration credentials. Key custody; depends on Q1. Recommended: move the KEK by sealed export, then rotate provider and GitHub App keys held by the Identity Service (`14`).
5. Soul Marketplace in v1? Product scope. Recommended: no; the format is designed only (`07` Q2).
6. Erasure in Vault history (C38 FOLLOW-UP). The options are undecided: encrypted personal notes or a history rewrite. Needs counsel. Recommended: the erasure window also applies to Vault bundles and remotes; the mechanism stays open.

MOVED TO SETTINGS: backup.offsite_target, backup.wal_archive_timeout, backup.offsite_rpo_target, backup.base_sets_kept, backup.offsite_keep_daily, backup.offsite_keep_weekly, backup.golden_parent_offsite, backup.include_child_vm_disks, backup.audit_head_offsite, backup.vault_bundle_hours, backup.drill_interval_days, backup.check_interval_hours, backup.volume_warn_pct, backup.volume_red_pct; referenced from other docs: erasure.backup_window_days (04), security.backup.include_cookie_profiles (15), vault.push_cadence (18) (DECISIONS-LOG round 13)

## Update 2026-11-13

- The Soul export keeps its scope exactly as designed above: no agent memory, no reputation and no Passport.
- The separate memory export (agent memory and reputation) is defined in doc 44 (section 4.x). It is permissioned and audited (doc 48). It is private to the company and its owner, and it has no Soul Marketplace target (doc 07, "Soul Marketplace: memory exclusion").
