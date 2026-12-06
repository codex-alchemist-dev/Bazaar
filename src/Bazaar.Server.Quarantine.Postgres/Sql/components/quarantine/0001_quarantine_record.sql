-- Quarantine records (docs/design/15-agent-safety.md "Quarantine"; docs/design/40-core-feature-modules-audit.md).
-- Component migration 0001 in the quarantine namespace. Records are append-only apart from the release columns: a release sets
-- released_by_* and keeps the row, so the audit trail shows both steps. At most one unreleased record exists per subject.
CREATE TABLE quarantine_record (
    id                 uuid        PRIMARY KEY,
    subject_kind       text        NOT NULL CHECK (subject_kind <> ''),
    subject_id         text        NOT NULL CHECK (subject_id <> ''),
    reason             text        NOT NULL CHECK (reason <> ''),
    created_by_id      text        NOT NULL CHECK (created_by_id <> ''),
    created_by_kind    text        NOT NULL CHECK (created_by_kind <> ''),
    released_by_id     text,
    released_by_kind   text,
    created_at         timestamptz NOT NULL DEFAULT now(),
    released_at        timestamptz,
    CHECK ((released_by_id IS NULL) = (released_by_kind IS NULL)),
    CHECK ((released_by_id IS NULL) = (released_at IS NULL))
);

-- The atomic guard: one active record per subject.
CREATE UNIQUE INDEX quarantine_record_active_subject
    ON quarantine_record (subject_kind, subject_id)
    WHERE released_by_id IS NULL;

-- The runtime role inserts records and sets the release columns. It never deletes a record.
GRANT SELECT, INSERT, UPDATE ON quarantine_record TO bazaar_app;
