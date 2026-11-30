-- Narrative track (docs/design/76-reimport-and-export-framework.md section 8.4).
-- Namespace "narrative" (BAZAAR-COMPONENTS section 5). Append-only: nothing here is ever updated or deleted by the module; a correction
-- is a new event. A line is a display aid, never evidence: the audit log is the evidence. No foreign keys leave this namespace.

CREATE TABLE narrative_event (
  event_id      uuid PRIMARY KEY,
  subject_kind  text NOT NULL,
  subject_id    text NOT NULL,
  stage         text NOT NULL,
  summary       text NOT NULL,
  detail        jsonb NOT NULL DEFAULT '{}',
  triggered_by  text NOT NULL,              -- Principal
  occurred_at   timestamptz NOT NULL DEFAULT now(),
  links         jsonb NOT NULL DEFAULT '{}'
);
CREATE INDEX narrative_subject ON narrative_event (subject_kind, subject_id, occurred_at);
