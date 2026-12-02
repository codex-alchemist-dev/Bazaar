-- docs/design/76-reimport-and-export-framework.md section 6.3. A session persists server side, so a closed pane or client loses nothing.
CREATE TABLE reimport_session (
  session_id    uuid PRIMARY KEY,
  snapshot_id   uuid NOT NULL REFERENCES reimport_snapshot,
  submitted_by  text NOT NULL,              -- Principal
  state         text NOT NULL CHECK (state IN
                  ('scanning','diffed','awaiting_review','committing','complete','abandoned','failed')),
  fields_applied int NOT NULL DEFAULT 0,
  conflicts_total int NOT NULL DEFAULT 0,
  conflicts_open  int NOT NULL DEFAULT 0,
  source_sha256 text NOT NULL,
  created_at    timestamptz NOT NULL DEFAULT now(),
  expires_at    timestamptz NOT NULL
);

CREATE TABLE reimport_conflict (
  conflict_id   uuid PRIMARY KEY,
  session_id    uuid NOT NULL REFERENCES reimport_session,
  target_kind   text NOT NULL,
  target_id     text NOT NULL,
  field         text NOT NULL,
  base_value    text NULL,
  ours_value    text NULL,                  -- ours as seen at diff time
  theirs_value  text NULL,
  group_key     text NULL,                  -- for grouped review, section 7
  state         text NOT NULL DEFAULT 'open' CHECK (state IN ('open','resolved','stale')),
  choice        text NULL,
  manual_value  text NULL,
  decided_by    text NULL,                  -- Principal
  on_behalf_of  text NULL,                  -- Principal
  decided_at    timestamptz NULL,
  UNIQUE (session_id, target_kind, target_id, field)
);
