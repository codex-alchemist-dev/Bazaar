# PostgreSQL 18 to 19 upgrade drill and gate (runbook)

Source: `docs/design/33-backup-dr-and-export.md`, "PostgreSQL major upgrade, 18 to 19" [PROPOSED]; `docs/design/42-deps-as-modules.md`, section 18 Q6 (OPEN; `pg_upgrade` with a dump as the fallback) (`pg_upgrade` with a dump as the fallback); `docs/ROADMAP-TECHNICAL.md`, T2. Run it after a change to the managed PostgreSQL layer, the backup engine, the install script or a PostgreSQL minor bump, and before every release.

CI is off on purpose, so both scripts are run by hand. They stand in for the `build-test-pg19` leg of `.github/workflows/ci.yml` and for the upgrade check of `postgres-bundle.yml`.

## 1. The upgrade drill

```
sudo scripts/drill/pg-upgrade-drill.sh [--skip-prereqs] [--prefix DIR] [--log FILE]
```

It needs root, Debian or Ubuntu, the .NET SDK on `PATH` (or `DOTNET_ROOT`), ports 7390 and 54320 free, and no real install at `/opt/bazaar`. It wipes nothing itself: remove an earlier install first (`pkill -u bazaar; rm -rf /opt/bazaar`).

Steps:

1. A clean managed install on PostgreSQL 18 (`scripts/install/install-linux.sh --development --pg-major 18 --extra-pg-major 19`). The extra flag installs the 19 packages and links `pg/19` next to `pg/18` in the bundle root.
2. Real state is written: a chat message with its event, a board card, a sealed Vault file and a pgvector probe table with an HNSW index. A fingerprint of all of it is taken, including the audit log prefix and its hash chain.
3. Negative checks: `db upgrade --to 19` is refused while the host runs, and `--to 20` is refused (one major at a time).
4. `Bazaar.Server.Host db upgrade --to 19` runs: a verified `pg_dump` (the restore point), `pg_upgrade --check`, then the copy-mode `pg_upgrade`, then the data volume marker is moved to the new cluster's system identifier (doc 63 [PROPOSED]).
5. Rollback proof: the 18 data directory is opened again and must match the fingerprint.
6. The host starts with `Bazaar:Database:Major=19`, must become ready, and the 19 cluster must match the fingerprint; the HNSW index must be used.
7. Two restarts, then another fingerprint check.
8. `db backup` on 19 writes a verified `bazaar-pg19-*.dump` (doc 33 step 5).

Exit 0 means every check passed (about 2.5 minutes on a warm machine; the first run also publishes the host).

## What real runs found

- **The host refused the upgraded cluster.** `pg_upgrade` gives the new cluster a new system identifier and the volume marker held the old one (`data_volume_identity_mismatch`). Fixed: `db upgrade` moves the marker, only from the old cluster's identifier (doc 63, PROPOSED; `DataVolumeInitializer.ReplacePostgresSystemIdentifierAsync`).
- **`pg_upgrade` stops its own servers just before it exits**, so a check for running `postgres` processes right after the command must wait a few seconds.

## Known gaps (found by the drill, not fixed here)

- **Rollback after the marker moved** is `Bazaar.Server.Host db rollback --to 18 --confirm` (doc 42 section 10.3, PROPOSED; see "Rollback" below). The marker is not changed when the upgrade fails before it.
- **`instance backup` and `storage seal-backfill`** were fixed on main (#2762, owner connection). This drill runs `instance backup` on 19 and writes no sealed column.

## Rollback

```
Bazaar.Server.Host db rollback --to 18 --confirm [--keep N]
```

Stop the host first (it refuses while the cluster port listens). The command goes exactly one major back from `Bazaar:Database:Major`, refuses without `--confirm` because writes made on 19 since the upgrade are not in the 18 directory, takes a verified dump of the 19 cluster (the only copy of those writes, under `backups/`), moves the data volume marker back to the 18 cluster's system identifier (only when the marker records the 19 one), and changes neither data directory. Then set `Bazaar:Database:Major` to 18 and start the host. To get the 19 writes back, restore that dump into the 18 cluster by hand. The 19 directory is kept, so `db upgrade --to 19` can be run again.

## 2. The PostgreSQL 19 gate

```
scripts/ci/pg19-gate.sh [--cmd "COMMAND"] [--with-upgrade-drill] [--port N]
```

Starts a throwaway PostgreSQL 19 cluster with pgvector and the CI leg's server settings, sets `BAZAAR_TEST_PG`, and runs `./build.sh` (restore, build, every test, format check) against it. `--cmd` narrows the run to one test project. `--with-upgrade-drill` runs the drill afterwards (needs root). Packages: `postgresql-19` and `postgresql-19-pgvector` from apt.postgresql.org.

## Not covered

- Windows: EDB has not published a PostgreSQL 19 Windows zip (watched by `pg19-edb-watch.yml`), so there is no 19 bundle to upgrade into. The Windows drill follows the bundle (`docs/FORWARD-FACING.md`).
- A restore of a PostgreSQL 19 base backup (needs the `instance backup` fix above).
- `pg_upgrade --link` (the runner always copies, so the old directory stays the rollback) and a real-size database (timing).
- Logical replication to a new line (doc 42 Q6 option c).
