-- Review inbox of model-proposed memory changes (docs/design/08-memory-system.md section 7.4). A candidate is held, not written: the Vault
-- gets a note only when the owner promotes it. Structured state only; a pending row is never indexed, retrieved or projected. Namespace constellation.
CREATE TABLE constellation_memory_inbox_item (
    id            uuid        PRIMARY KEY,
    agent_id      text        NOT NULL CHECK (agent_id <> ''),
    op            text        NOT NULL CHECK (op IN ('create', 'rewrite', 'deprecate')),
    kind          text        NOT NULL CHECK (kind IN ('patch', 'failure_lesson')),
    target_path   text        NOT NULL CHECK (target_path <> ''),
    base_version  bigint,
    note_text     text        NOT NULL CHECK (octet_length(note_text) <= 8192),
    title         text        NOT NULL,
    derived_from  text[]      NOT NULL DEFAULT '{}',
    tainted       boolean     NOT NULL,
    reason        text        NOT NULL DEFAULT '',
    run_id        text        NOT NULL,
    status        text        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'promoted', 'rejected', 'stale')),
    decided_by    text,
    decided_at    timestamptz,
    decision_note text,
    created_at    timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX constellation_memory_inbox_agent_idx ON constellation_memory_inbox_item (agent_id, status, created_at DESC);

GRANT SELECT, INSERT, UPDATE, DELETE ON constellation_memory_inbox_item TO bazaar_app;
