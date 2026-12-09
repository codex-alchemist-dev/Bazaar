-- Data-subject requests (docs/design/48 section 12): one row per export, deletion or access request.
-- person_id is not a foreign key: the person row may be erased while the request record must stay as the proof that it was handled.
-- The row holds ids, codes and counts only, never a personal value.
CREATE TABLE dsr_request (
    id                    uuid        PRIMARY KEY,
    person_id             uuid        NOT NULL,
    kind                  text        NOT NULL CHECK (kind IN ('Export', 'Deletion', 'Access')),
    status                text        NOT NULL CHECK (status IN ('Open', 'InProgress', 'Completed', 'Refused')),
    received_at           timestamptz NOT NULL,
    due_at                timestamptz NOT NULL,
    requested_by          text        NOT NULL,
    result_ref            text,
    outcome               text,
    erasure_key_outcome   text,
    erasure_removed       integer,
    erasure_failed        integer,
    erasure_tombstones    integer,
    erasure_complete      boolean,
    closed_at             timestamptz
);
CREATE INDEX dsr_request_received_idx ON dsr_request (received_at DESC, id);
CREATE INDEX dsr_request_status_idx ON dsr_request (status, received_at DESC);

-- The runtime role may add a request and move its state, but never rewrite who, what or when, and never delete.
GRANT SELECT, INSERT ON dsr_request TO bazaar_app;
GRANT UPDATE (status, result_ref, outcome, erasure_key_outcome, erasure_removed, erasure_failed, erasure_tombstones, erasure_complete, closed_at)
    ON dsr_request TO bazaar_app;
