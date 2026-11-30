-- docs/design/76-reimport-and-export-framework.md section 6.3. The base values live here, so a hand-edited file cannot forge its own base.
CREATE TABLE reimport_snapshot (
  snapshot_id   uuid PRIMARY KEY,
  token_id      uuid UNIQUE NULL,           -- export round-trip token
  source_kind   text NOT NULL,              -- 'export-run' | 'import-job'
  source_ref    text NOT NULL,              -- export_run.run_id or import job id
  created_at    timestamptz NOT NULL DEFAULT now(),
  created_by    text NOT NULL,              -- Principal
  expires_at    timestamptz NULL
);

CREATE TABLE reimport_snapshot_item (
  snapshot_id   uuid NOT NULL REFERENCES reimport_snapshot,
  target_kind   text NOT NULL,              -- 'kanban_task','vault_file','setting','gc_message'
  target_id     text NOT NULL,
  target_ver    text NOT NULL,              -- task version, commit sha, GC message version no
  fields        jsonb NOT NULL,             -- projected field map (the base)
  PRIMARY KEY (snapshot_id, target_kind, target_id)
);
