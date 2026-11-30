-- Capability drift findings (doc 74 section 8). The last result of each check. NotRun is a stored outcome, never counted clean.
-- Numbered 0004 to follow the design document's section 6.5 numbering; 0003 is reserved for the queue table (the queue is off by default).

CREATE TABLE capability_finding (
    check_id      text NOT NULL CHECK (btrim(check_id) <> ''),
    subject       text NOT NULL,
    expected_path text NOT NULL,
    actual_path   text NOT NULL,
    outcome       text NOT NULL CHECK (outcome IN ('clean', 'drifted', 'not_run')),
    detail        text NOT NULL DEFAULT '',
    checked_at    timestamptz NOT NULL,
    PRIMARY KEY (check_id, subject)
);
