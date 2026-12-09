-- Auto-rollback of a halted build in the canary or early ring (docs/design/49-gap-decisions-operations.md section 6, owner decision 2026-12-09).
-- rollback_pending is true from the halt until the rollback request is accepted; the evaluation job retries while it is true.

ALTER TABLE rollout_release ADD COLUMN rollback_pending boolean NOT NULL DEFAULT false;

DROP INDEX rollout_release_attention_idx;
CREATE INDEX rollout_release_attention_idx ON rollout_release (status_changed_at)
    WHERE status = 'rolling' OR (status = 'halted' AND (NOT halt_alerted OR rollback_pending));
