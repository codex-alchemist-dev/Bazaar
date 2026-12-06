-- NOT in doc 76 section 6.3: added so a Postgres session store keeps what the in-memory store keeps. Listed under QUESTIONS for the owner.
-- 1. The stable rejection code (ReimportErrors) of a failed session, so a rejection read back after a restart still says why.
-- 2. snapshot_id may be null: a submission rejected before any snapshot is found (missing or forged token, unknown snapshot) is still
--    recorded as a failed session. Such a session holds no base and writes nothing.
ALTER TABLE reimport_session ADD COLUMN error text NULL;
ALTER TABLE reimport_session ALTER COLUMN snapshot_id DROP NOT NULL;
