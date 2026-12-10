# Clean-machine install (Linux and Windows)

`install-linux.sh` (Debian or Ubuntu, run with `sudo`) and `install-windows.ps1` (Windows, PowerShell 7) take a clean machine to a
running, migrated `Bazaar.Server.Host`, with no prompts, and log every step (docs 03, 37, 42 section 6.8, 45 and 63).

    sudo scripts/install/install-linux.sh --development [--prefix DIR] [--log FILE] [--skip-prereqs] [--keep-running] [--no-recovery-check]
    pwsh scripts/install/install-windows.ps1 -PgBundle DIR [-Prefix V:\git\bazaar-install] [-Log FILE] [-KeepRunning] [-NoRecoveryCheck]

Both scripts use managed database mode (`Bazaar__Database__Mode=Managed`): the host runs its own private PostgreSQL 18 with pgvector,
and the script creates no database, role or system cluster. The flow, in order: preflight, prerequisites (PostgreSQL binaries, .NET SDK
from `global.json`), `dotnet publish` of the host, a setup plan file (dev-plain volume, file KEK, first-run default agent seed off),
`storage bootstrap --setup-plan <plan>` (volume, KEK, managed cluster with its sealed password), `migrate`, host start, the plan sent through
`POST /setup/plans` and `POST /setup/plans/{hash}/apply`, smoke checks on `/health/live`, `/health/ready` and `/status`, and a
kill-postgres recovery check (the host must bring PostgreSQL back). Everything binds to 127.0.0.1, no secret is written to a file or the log
by the script, and exit 0 means every required check passed. The Windows script needs a built PostgreSQL bundle (`-PgBundle`, or `-BuildBundle`),
keeps all paths under `-Prefix` (it refuses `C:`), and runs the one command that needs elevation (the Visual C++ runtime, if missing)
through Windows `sudo`; it never asks for a manual elevated step. Only the dev-plain volume is covered; a production luks2 volume is not.

Files go under the prefix (Linux `--prefix`, default `/opt/bazaar`; Windows `-Prefix`, default `V:\git\bazaar-install`): `app/`, `boot/`, `data/`, `host.log`, `bazaar-setup.json`.

## Known limits

- **Apply works for this plan.** Both scripts end with the setup plan applied (HTTP 200, `appliedSteps` listed in the log) and
  the host restarted once to prove the configuration setup wrote starts again. If apply returns anything else the log says which
  step stopped it, and the script still passes only when the smoke checks pass.
- **The Windows bundle must be complete.** `-PgBundle` needs `18\bin` with `postgres`, `initdb`, `pg_ctl`, `pg_controldata` and `psql`, and
  `lib\vector.dll` with its extension files (the output of `packaging/postgres/build-pgvector-windows.ps1`).
- **The bootstrap code is single use.** Validating and applying are two calls, so the script restarts the host between them
  to get a fresh code. A real unattended flow should either accept `--config` on the host or let validate not consume the code
  (a question for the setup wizard thread).
- **Windows custody is DPAPI.** `install-windows.ps1` plans `custody.kekProvider` and `custody.identityKek` as `dpapi` (doc 45 section 1.6, doc 14), so the key file `boot\keys\kek-dpapi.bin` opens only for the account that ran the install, on this machine. Windows has no SIGTERM for a console process, so the script ends the host hard and then stops the cluster with `pg_ctl` itself (a cluster left running would be adopted by the next host, which does not supervise an adopted cluster). The kill-postgres check ends the postmaster only (the counterpart of `kill -9`) and expects the host to bring the cluster back within about 90 s. It was run end to end on Windows 11 (2026-12-10): clean install, setup apply (HTTP 200), restart, smoke checks and recovery in about 3 s.
- A first `dotnet publish` right after a fresh SDK install failed once with no output; the script retries once.

Reference log from a real clean run: `docs/audit/install-clean-run-2026-11-22.txt`. The same script runs on a hosted
`ubuntu-latest` runner in the `install-clean-linux` workflow (manual and nightly).
