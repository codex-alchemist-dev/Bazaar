# Backup and restore drill (runbook)

Source: `docs/design/33-backup-dr-and-export.md`, drill checklist and WP13. Run it quarterly (`backup.drill_interval_days`, default 90) and after any change to the backup engine, the archiver or PostgreSQL major version. Only the owner runs restores.

This runbook covers the PostgreSQL base-plus-WAL path. The offsite copy, the Vault remote push and the Soul snapshot are checked separately (doc 33 checklist items 2 and 4).

## Before you start

- Use a scratch host or a scratch data directory. Never restore over a live data root; the restore runner refuses a non-empty target.
- Have a base set and its `bazaar-backup-set.json` sidecar from `BaseBackupJob`.
- Have the WAL archive directory that `archive_command` filled.
- Pick a UTC recovery target time and record it before the drill starts.

## Steps

1. **Check the base set.** Run `pg_verifybackup <set>`. It must print no errors.
2. **Check the major version.** `PG_VERSION` in the set must equal the server's expected major (`RestoreSchemaMismatchException` otherwise).
3. **Restore into an empty directory** with `RestoreRunner` (or the same settings by hand):
   - `restore_command` fetches archived WAL from the archive directory.
   - `recovery_target_time = '<UTC target>+00'`.
   - `recovery_target_action = 'promote'`.
   - `archive_mode = 'off'`, so the restored instance never archives into the primary's archive.
   - Create `recovery.signal`. Remove the sidecar from the restored directory.
4. **Start the restored server** on a scratch port. Wait until `select pg_is_in_recovery()` returns `f`. A count taken during recovery is not evidence.
5. **Check the rows.** Counts and the maximum sequence must match the rows committed before the target time: `select count(*), count(distinct i), max(i)`.
6. **Check the offsite copy** (when configured): newest offsite WAL age within `backup.offsite_rpo_target`; restic `snapshots` lists the expected tags.
7. **Record** elapsed times, byte sizes and the target time in the drill log.
8. **Stop** the restored server with `pg_ctl -m fast stop` and delete the scratch directory.

## Recorded drill (2026-10-30, Linux, PostgreSQL 16 in the cloud sandbox): historical

Historical: this run was on PostgreSQL 16. The managed PostgreSQL 18 drill below (2026-12-12) is the current record.

- Primary: 200 rows; base backup `pg_basebackup -F p -X stream --manifest-checksums=SHA256`; `pg_verifybackup` passed.
- Target time between row 150 and row 151 (UTC).
- Restored and promoted: 150 rows, 150 distinct values, maximum 150, last commit before the target. Pass.
- Gaps: this ran on PostgreSQL 16, not the repo's PostgreSQL 18 target; `archive_command` used `cp`, not the Bazaar archiver; the restic and Windows steps were not run.

## Live WAL archive, instance export and offsite (2026-12-12, Linux, managed PostgreSQL 18)

`sudo scripts/drill/backup-restore-drill.sh` runs these after the base drill (`--no-extras` skips them; restic must be installed):

1. The host starts the cluster with `Bazaar:Database:ServerSettings` (`archive_mode`, `archive_timeout`, `archive_command` = the host's `wal-archive` command). `instance export --to <folder> --wal <archive>` takes the base set, forces a segment switch, waits for the archiver and copies the archive into `<folder>/wal`. The export is restored on empty roots with `instance restore` (it replays the bundled WAL to the end) and the fingerprint must equal the one taken before the first backup.
2. Point in time: a base bundle, a row written, a recorded UTC time, a second row, a segment switch. `instance restore --wal <archive> --target-time <UTC>` must keep the first row and drop the second.
3. Offsite: with no target configured `offsite push` refuses; with a local restic repository (`Bazaar__Backup__Offsite__Target=restic_s3`, `Repository=<folder>`, `CredentialsRef=file:<file with RESTIC_PASSWORD=...>`) the export and the WAL archive are pushed, two bundle pushes leave one bundle snapshot (daily retention) and one WAL snapshot, both are pulled back byte for byte, and the pulled bundle restores to the same fingerprint. The restic password must appear in no log.

To archive from the first start of a real install, pass `--wal-archive <folder on another disk>` to `install-linux.sh`. Nothing archives by default.

## Not yet drilled

- Windows (the owner's PC, `pg_basebackup` and the archiver under the service account). Doc 33 flags this as the largest unverified risk.
- A restore on the owner's PC from offsite credentials alone, with the repository password on a clean machine (checklist item 7).

## Instance bundle drill (managed single-host install, 2026-12-10)

Source: `docs/design/33-backup-dr-and-export.md`, "Local instance bundle and the `instance` host commands" (PROPOSED). The release gate is the script `scripts/drill/backup-restore-drill.sh` (Linux, root, about 2 minutes on a warm cache; `--skip-prereqs` when PostgreSQL 18 and the SDK are installed). It runs against a clean managed install made by `scripts/install/install-linux.sh --development`:

1. Writes real state: a chat message with its event and version, a board card, a sealed Vault file, and takes a fingerprint (row counts, message body, card title, the audit log prefix and hash chain, the wrapped data encryption keys, the sealed Vault files, the sealed superuser password file, the configuration).
2. `instance backup --to <folder>` while the host runs. The bundle must hold a manifest and no KEK file. The KEK is escrowed offline by copying `boot/keys` elsewhere.
3. Negative checks: a restore over a populated install and a backup over an existing folder are refused.
4. Destroys the data root and the boot root.
5. Negative controls: a tampered bundle is refused and writes nothing; a wrong KEK restores files but the host refuses to start.
6. `instance restore --from <folder> --kek <escrowed keys folder>` into the empty roots, then starts the host and waits for `/health/ready` (the data volume guard, the KEK, the sealed superuser password).
7. `storage seal-backfill verify` must be clean, the fingerprint must be identical (the audit log may only have grown past its old head, with an unbroken hash chain), and the host must restart twice.

By hand, the same steps are: `Bazaar.Server.Host instance backup --to <new folder>`, then on the new or emptied machine `Bazaar.Server.Host instance restore --from <folder> --kek <keys folder>`, then start the host. Run both as the service account with the host's environment.

Known limits (doc 33, Local instance bundle, point 5): the recovery point is the time of the last bundle (no WAL archive on the managed cluster, so no point-in-time recovery); nothing schedules a bundle yet; a fresh install has no sealed column rows, so the drill seals one itself (a plain `entry_ref` row, sealed with `storage seal-backfill --table entry_ref`, host stopped, before the backup) and after the restore `storage seal-backfill verify` must open it and the fingerprint must show the same ciphertext, nonce and key id; on Windows the escrowed KEK (`kek-dpapi.bin`) is DPAPI-wrapped, so a restore works on the same machine and account only.

The drill's host runs with `Bazaar:Ops:DataDirectory` and `Bazaar:Kodo:DataDirectory` under the data root (as `install-linux.sh` sets them, doc 58: the default is the machine-wide application data folder, which the service account cannot write), and checks that `ops/server-status.json` appears after the restored host starts. The bundle leaves `ops/` and `kodo/` out: they are status files the host rewrites every few seconds, not state.

### Windows

`scripts/drill/backup-restore-drill.ps1` is the same drill for a managed Windows install (PowerShell 7, no elevation): `pwsh scripts/drill/backup-restore-drill.ps1 -PgBundle <dir holding 18\bin> [-Prefix V:\git\bazaar-drill] [-StatusPort 7390] [-DbPort 54320] [-SkipInstall]`. It installs with `scripts/install/install-windows.ps1`, keeps everything under the prefix (it refuses `C:`), binds to 127.0.0.1, and runs the same seven steps. Differences from Linux: the cluster is opened for the fingerprint with `pg_ctl` and a throwaway trust file over loopback TCP (no socket directory), the wrong-KEK control is a random `kek-dpapi.bin`, and the host is ended hard and its cluster stopped with `pg_ctl` between steps.
