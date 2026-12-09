# Local dev run

Starts Postgres (or uses `BAZAAR_DB`), runs `migrate`, then the server host with dev auth.
Needs the .NET 11 SDK, openssl, and PostgreSQL 18 with pgvector (the schema uses `uuidv7()`). Local Postgres needs passwordless `sudo -u postgres` (or root).
If the local cluster is not on 5432, set `BAZAAR_PG_PORT`; without it, up.sh uses the port of the best cluster `pg_lsclusters` lists (online first, then newest version).

**Linux / macOS**

    scripts/dev/up.sh
    # or against your own database:
    BAZAAR_DB='Host=...;Database=...;Username=...;Password=...' scripts/dev/up.sh

The run also creates a dev Vault (a git repo under the dev data folder) and sets the `Memory:Vault:*` and `Constellation:VaultId` keys so memory and the Constellation have data; `BAZAAR_DEV_VAULT=0` turns that off.

The run also seeds one dev chat (`scripts/dev/seed-dev-chat.sql`) with the owner and the dev agent `Charles` as members, and configures `Charles` as the responder persona. Fixed local ids: owner `00000000-0000-7000-8000-000000000001`, agent `...0002`, chat `...0003`. The chat is a `general` chat: an `@Charles` mention wakes the agent now, and any other message reaches it through the digest (every two hours). A two-member chat of type `dm` wakes the agent on every message (doc 06 "Wake model"). Its model calls need a model policy and a FreeLLMAPI route; until those exist, the server logs `policy_denied` and posts nothing.

Status: `http://127.0.0.1:7390/status`, readiness: `http://127.0.0.1:7390/health/ready`.

**Windows PowerShell** (uses your own Postgres; no script)

    $env:BAZAAR_DB = 'Host=127.0.0.1;Database=bazaar_dev;Username=bazaar;Password=...'
    $env:Bazaar__DevAuth__Enabled = 'true'
    $env:Bazaar__DevAuth__TokenSecret = 'env:BAZAAR_DEV_TOKEN'
    $env:BAZAAR_DEV_TOKEN = [guid]::NewGuid().ToString('N')   # keep this value
    dotnet run --project src\Bazaar.Server.Host -- migrate --Bazaar:Host:DataRoot=$env:LOCALAPPDATA\bazaar-dev --Bazaar:Host:DatabaseConnectionReference=env:BAZAAR_DB
    dotnet run --project src\Bazaar.Server.Host -- --Bazaar:Host:DataRoot=$env:LOCALAPPDATA\bazaar-dev --Bazaar:Host:DatabaseConnectionReference=env:BAZAAR_DB

The token and password are never written to git. The dev token is saved by `up.sh` under `~/.local/share/bazaar-dev` (outside the repo).

## FreeLLMAPI smoke test

Checks your FreeLLMAPI endpoint, unified key and fallback trail without the Bazaar server. Needs only `curl` and `python3`. Flags: `--stream` (SSE chunks), `--tools` (tool-call round trip). Exit 0 = pass, 1 = fail, 3 = rate limited (429).

**Linux**

    export FREELLMAPI_KEY='freellmapi-...'        # never printed
    scripts/dev/freellmapi-smoke.sh --stream --tools
    # other endpoint or model:
    FREELLMAPI_URL=http://127.0.0.1:3001/v1 FREELLMAPI_MODEL=auto scripts/dev/freellmapi-smoke.sh

**Windows PowerShell** (from the repo root, through Git Bash or WSL `bash`)

    $env:FREELLMAPI_KEY = "freellmapi-..."
    bash scripts/dev/freellmapi-smoke.sh --stream --tools
