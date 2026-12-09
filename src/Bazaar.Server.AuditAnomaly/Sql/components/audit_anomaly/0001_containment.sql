-- Anomaly containments (docs/design/48-gap-decisions-security-identity.md section 5.6). Owner: component audit-anomaly.
-- Component migration 0001 in the audit_anomaly namespace. One row per containment; the row is what undo finds.
-- Holds no personal data: the target is an agent or session id, the actions are kill-switch flags.

CREATE TABLE containment (
    id             uuid        PRIMARY KEY,
    target_scope   text        NOT NULL CHECK (target_scope IN ('agent', 'session', 'global')),
    target_id      text,
    actions        integer     NOT NULL CHECK (actions > 0),
    reason         text        NOT NULL,
    applied_by     text        NOT NULL,
    applied_at     timestamptz NOT NULL,
    undoable_until timestamptz NOT NULL,
    state          text        NOT NULL CHECK (state IN ('in_force', 'undone'))
);

CREATE INDEX containment_state_idx ON containment (state, applied_at);
