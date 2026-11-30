-- Skimmer Bouncer: record a scorer failure apart from a plain defer (docs/design/13-skimmer-bouncer.md, "Failure" and "Measurement").
-- A timeout, error or bad output from the scorer used to be stored as path 'default' with no score, which is the same row a
-- low score or "nothing to score" produces, so shadow data could not tell an outage from a real defer. The new path value
-- 'scorer_failed' is always a defer with no score. The constraint is replaced, not the data: existing rows stay valid.

ALTER TABLE wake_decisions DROP CONSTRAINT wake_decisions_path_check;
ALTER TABLE wake_decisions ADD CONSTRAINT wake_decisions_path_check
    CHECK (path IN ('mention', 'dm', 'critical', 'quarantine', 'scored', 'scorer_failed', 'default'));
