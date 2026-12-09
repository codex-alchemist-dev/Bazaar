-- Durable backup run log (docs/design/33-backup-dr-and-export.md "Durable run log", PROPOSED). Namespace "backup". Owned by
-- Bazaar.Server.Components.Backup.Postgres. One row per run, written as Running and updated when the run ends, so the status card and
-- alerts keep their history across a restart. No secrets: detail is a snapshot id or an exception type. No foreign keys leave this namespace.

CREATE TABLE backup_run (
    run_id      uuid        PRIMARY KEY,
    kind        text        NOT NULL CHECK (kind <> ''),
    state       text        NOT NULL CHECK (state IN ('Running', 'Succeeded', 'Failed')),
    started_at  timestamptz NOT NULL,
    finished_at timestamptz,
    bytes       bigint      NOT NULL DEFAULT 0 CHECK (bytes >= 0),
    set_id      text,
    detail      text
);

-- Recent(n) reads the newest runs.
CREATE INDEX backup_run_started_at ON backup_run (started_at DESC);
