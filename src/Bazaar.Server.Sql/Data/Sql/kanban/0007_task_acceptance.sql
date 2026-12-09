-- Acceptance criteria with verifier-only pass flags (doc 12, "Acceptance contract and verifier-only pass flags", PROPOSED; vendor study brief B6).
-- Builds on 0012 and 0001. A task may carry a list of criteria. The list is created before work starts and never edited: task_criteria is
-- append-only. A criterion's pass is one append-only row in task_criterion_passes, written only through the task service, which accepts it only
-- from the server verifier (the system actor, with a passing check_runs row) or a named reviewer. A pass is written in the same transaction as
-- its task.criterion_passed event, and the Review to Done guard reads it under the task's row lock. No stored task state is added.

CREATE TABLE task_criteria (
    criterion_id uuid        PRIMARY KEY DEFAULT uuidv7(),
    task_id      uuid        NOT NULL REFERENCES tasks (id),
    position     integer     NOT NULL CHECK (position >= 0),
    -- The criterion's text and steps, sealed whole as one JSON body (doc 63 section 9, class A): AES-256-GCM ciphertext, nonce and key id.
    body_ct      bytea       NOT NULL,
    body_nonce   bytea       NOT NULL,
    body_key_id  uuid        NOT NULL,
    -- Who normally verifies it: the server gate (a passing check run on a linked PR) or a named reviewer. Either may set the pass.
    verified_by  text        NOT NULL CHECK (verified_by IN ('gate', 'reviewer')),
    created_by   text        NOT NULL,
    created_at   timestamptz NOT NULL DEFAULT now(),
    UNIQUE (task_id, position)
);

CREATE TABLE task_criterion_passes (
    criterion_id uuid        PRIMARY KEY REFERENCES task_criteria (criterion_id),
    task_id      uuid        NOT NULL REFERENCES tasks (id),
    -- 'system' for the server verifier, or the reviewer's actor text (owner:<id> or agent:<id>).
    passed_by    text        NOT NULL,
    -- The check_runs row that backs a verifier pass. Null for a named reviewer.
    check_run_id uuid        NULL,
    passed_at    timestamptz NOT NULL DEFAULT now(),
    CHECK ((passed_by = 'system' AND check_run_id IS NOT NULL) OR (passed_by <> 'system' AND check_run_id IS NULL))
);
CREATE INDEX task_criterion_passes_task_idx ON task_criterion_passes (task_id);

CREATE TRIGGER task_criteria_append_only BEFORE UPDATE OR DELETE ON task_criteria
    FOR EACH ROW EXECUTE FUNCTION gc_append_only();
CREATE TRIGGER task_criteria_no_truncate BEFORE TRUNCATE ON task_criteria
    FOR EACH STATEMENT EXECUTE FUNCTION gc_append_only();
CREATE TRIGGER task_criterion_passes_append_only BEFORE UPDATE OR DELETE ON task_criterion_passes
    FOR EACH ROW EXECUTE FUNCTION gc_append_only();
CREATE TRIGGER task_criterion_passes_no_truncate BEFORE TRUNCATE ON task_criterion_passes
    FOR EACH STATEMENT EXECUTE FUNCTION gc_append_only();

ALTER TABLE task_events DROP CONSTRAINT task_events_kind_check;
ALTER TABLE task_events ADD CONSTRAINT task_events_kind_check CHECK (kind IN (
    'task.created', 'task.transitioned', 'task.blocked', 'task.unblocked', 'task.edge_changed',
    'task.guard_refused', 'task.gate_decided', 'task.due_passed', 'task.gate_recorded', 'task.review_approved',
    'task.criteria_added', 'task.criterion_passed'));

GRANT SELECT, INSERT ON task_criteria, task_criterion_passes TO bazaar_app;
