-- Export run records (docs/design/76-reimport-and-export-framework.md section 5.4).
-- Namespace "export_framework" (the manifest id export-framework with '-' replaced by '_', BAZAAR-COMPONENTS section 5).
-- Rows are history: a run, a refusal or a failure is never deleted. The files live in the blob store, not in this table.
-- No foreign keys leave this namespace.

CREATE TABLE export_run (
  run_id        uuid PRIMARY KEY,
  provider_id   text NOT NULL,
  format_ver    text NOT NULL,
  requester     text NOT NULL,            -- Principal text form, kind:id
  scope_kind    text NOT NULL,
  scope_id      text NULL,
  state         text NOT NULL CHECK (state IN ('queued','running','complete','failed','incomplete')),
  files         jsonb NOT NULL DEFAULT '[]',   -- [{path, sha256, bytes}]
  token_id      uuid NULL,
  started_at    timestamptz NOT NULL DEFAULT now(),
  finished_at   timestamptz NULL,
  error_code    text NULL
);
CREATE INDEX export_run_requester ON export_run (requester, started_at DESC);
