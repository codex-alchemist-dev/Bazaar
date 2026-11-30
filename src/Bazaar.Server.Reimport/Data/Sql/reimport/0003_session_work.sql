-- NOT in doc 76 section 6.3: added so the service flow of section 6.7 can persist what the in-memory store keeps today. Listed under
-- QUESTIONS for the owner. Both tables hold field values, so they follow the session's retention and erasure rules (doc 76 section 13).

-- Clean fields not yet written (needed when reimport.commit_clean_first is off, and for a retry after a failed batch).
CREATE TABLE reimport_pending_write (
  session_id    uuid NOT NULL REFERENCES reimport_session,
  target_kind   text NOT NULL,
  target_id     text NOT NULL,
  fields        jsonb NOT NULL,
  applied       bool NOT NULL DEFAULT false,
  PRIMARY KEY (session_id, target_kind, target_id)
);

-- Theirs values that could not be read as the field's type: reported to the human, never written (doc 76 section 6.2).
CREATE TABLE reimport_rejected_field (
  session_id    uuid NOT NULL REFERENCES reimport_session,
  target_kind   text NOT NULL,
  target_id     text NOT NULL,
  field         text NOT NULL,
  raw_value     text NULL,
  reason        text NOT NULL
);
CREATE INDEX reimport_rejected_field_session ON reimport_rejected_field (session_id);
