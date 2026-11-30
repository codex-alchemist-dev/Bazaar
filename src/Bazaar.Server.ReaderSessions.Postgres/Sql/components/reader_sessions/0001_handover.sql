-- Reader sessions (docs/design/15-security-taint-and-approvals.md, "Reader and actor sessions (v1)" and "Hand-over rows and delivery").
-- handover: one validated (or quarantined) reader output. payload holds only validated fields for an accepted row and '{}' for a
-- quarantined one; the raw external text is never stored. agent_id is the agent the reader session ran for.
CREATE TABLE IF NOT EXISTS handover (
    id                uuid        PRIMARY KEY,
    reader_session_id uuid        NOT NULL,
    agent_id          text        NOT NULL,
    schema_id         text        NOT NULL,
    status            text        NOT NULL CHECK (status IN ('accepted', 'quarantined', 'released')),
    payload           jsonb       NOT NULL DEFAULT '{}'::jsonb,
    source_refs       uuid[]      NOT NULL DEFAULT '{}',
    reject_code       text        NULL,
    reject_detail     text        NULL,
    released_by       text        NULL,
    released_at       timestamptz NULL,
    created_at        timestamptz NOT NULL DEFAULT now()
);


-- Reader scratch (doc 15 Q3: same machine, purged at session end). purged_session is a tombstone so a late write to a purged
-- session is refused, as the in-memory store does. created_at lets an operator sweep scratch a crash left behind.
CREATE TABLE IF NOT EXISTS reader_scratch (
    session_id uuid        NOT NULL,
    key        text        NOT NULL,
    value      text        NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (session_id, key)
);

CREATE TABLE IF NOT EXISTS reader_scratch_purged (
    session_id uuid        PRIMARY KEY,
    purged_at  timestamptz NOT NULL DEFAULT now()
);
