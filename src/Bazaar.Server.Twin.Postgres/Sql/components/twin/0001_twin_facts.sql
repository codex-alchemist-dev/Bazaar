-- Digital Twin fact index (docs/design/25-company-systems-knowledge.md, Digital Twin row: twin_facts(project_id, kind, subject, value, confidence, status, source_refs[])).
-- A derived index over repo, lock, Vault and Kanban sources. Every row is rebuilt from its sources, never edited by hand, so a rebuild may drop and refill it.
-- The identity is (project_id, kind, subject); fact_id is the stable id the pane and prose cite (tf- and 16 hex characters of the identity's SHA-256).
-- status is active, stale (a source changed before the next rebuild) or superseded (a later rebuild no longer produced the fact).
-- trust is the TwinTrust value (doc 08 tier); source_refs is a JSON array of {"kind","ref","commit"} objects, with commit null when absent.

CREATE TABLE twin_facts (
    project_id   text             NOT NULL CHECK (btrim(project_id) <> ''),
    kind         text             NOT NULL CHECK (btrim(kind) <> ''),
    subject      text             NOT NULL CHECK (btrim(subject) <> ''),
    fact_id      text             NOT NULL UNIQUE,
    value        text             NOT NULL,
    confidence   double precision NOT NULL CHECK (confidence >= 0 AND confidence <= 1),
    status       text             NOT NULL CHECK (status IN ('active', 'stale', 'superseded')),
    trust        smallint         NOT NULL CHECK (trust >= 0 AND trust <= 3),
    origin_kind  text             NOT NULL CHECK (btrim(origin_kind) <> ''),
    source_refs  jsonb            NOT NULL DEFAULT '[]',
    observed_at  timestamptz      NULL,
    extracted_at timestamptz      NOT NULL,
    PRIMARY KEY (project_id, kind, subject)
);

CREATE INDEX twin_facts_project_status ON twin_facts (project_id, status);
