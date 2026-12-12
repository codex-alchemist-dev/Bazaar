-- Review inbox of model-proposed memory changes (docs/design/08-memory-system.md section 7.4). A candidate is held, not written: the Vault
-- gets a note only when the owner promotes it. Structured state only; a pending row is never indexed, retrieved or projected. Namespace constellation.
-- The proposed note text, its title and the model's reason are one sealed payload (class A, docs/design/63 section 9): payload_ct, payload_nonce, payload_key_id.
-- The plain columns are structure (agent, op, kind, path, status, who decided, a short decision code); none holds model or note text.
CREATE TABLE constellation_memory_inbox_item (
    id             uuid        PRIMARY KEY,
    agent_id       text        NOT NULL CHECK (agent_id <> ''),
    op             text        NOT NULL CHECK (op IN ('create', 'rewrite', 'deprecate')),
    kind           text        NOT NULL CHECK (kind IN ('patch', 'failure_lesson')),
    target_path    text        NOT NULL CHECK (target_path <> ''),
    base_version   bigint,
    payload_ct     bytea       NOT NULL,
    payload_nonce  bytea       NOT NULL,
    payload_key_id uuid        NOT NULL,
    derived_from   text[]      NOT NULL DEFAULT '{}',
    tainted        boolean     NOT NULL,
    run_id         text        NOT NULL,
    status         text        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'promoted', 'rejected', 'stale')),
    decided_by     text,
    decided_at     timestamptz,
    decision       text,
    created_at     timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX constellation_memory_inbox_agent_idx ON constellation_memory_inbox_item (agent_id, status, created_at DESC);

GRANT SELECT, INSERT, UPDATE, DELETE ON constellation_memory_inbox_item TO bazaar_app;
