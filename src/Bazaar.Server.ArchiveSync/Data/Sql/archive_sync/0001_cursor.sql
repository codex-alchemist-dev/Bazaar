-- docs/design/76-reimport-and-export-framework.md section 9.4. The doc names the folder archive-sync; the migration namespace is the
-- component id with '-' as '_' (ComponentManifest.MigrationNamespace), so the folder is archive_sync.
CREATE TABLE archive_sync_target (
  target_id     text PRIMARY KEY,           -- operator-chosen id of a child
  kind          text NOT NULL,              -- 'restic-s3','restic-b2','custom',...
  enabled       bool NOT NULL DEFAULT true,
  paused_reason text NULL,
  last_ok_at    timestamptz NULL
);

CREATE TABLE archive_sync_cursor (
  target_id     text NOT NULL REFERENCES archive_sync_target,
  stream        text NOT NULL,              -- 'wal','base','vault-bundle','blobs'
  last_item     text NOT NULL,
  confirmed_at  timestamptz NOT NULL,
  PRIMARY KEY (target_id, stream)
);

CREATE TABLE archive_sync_manifest (
  target_id     text NOT NULL REFERENCES archive_sync_target,
  object_key    text NOT NULL,
  sha256        text NOT NULL,
  confirmed_at  timestamptz NOT NULL,
  PRIMARY KEY (target_id, object_key)
);

CREATE TABLE archive_sync_snapshot (
  snapshot_id   text PRIMARY KEY,
  per_target    jsonb NOT NULL              -- {target_id: child snapshot id}
);
