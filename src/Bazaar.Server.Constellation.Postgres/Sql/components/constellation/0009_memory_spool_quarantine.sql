-- Quarantine for spooled memory writes the Vault can never commit (docs/design/08-memory-system.md section 3 and 6.3). A company or project
-- memory_store used to be spooled although the batch writer refuses every path outside the agent's own area; that one row blocked every later
-- write of the agent. Such a row is now set aside, kept with its reason, and no longer replayed or retried. Nothing is deleted.
-- agent_id lets a replay attribute a write whose path names no agent (a company candidate).
ALTER TABLE constellation_memory_spool
    ADD COLUMN agent_id          text        NULL,
    ADD COLUMN quarantined_at    timestamptz NULL,
    ADD COLUMN quarantine_reason text        NULL;

ALTER TABLE constellation_memory_spool ADD CONSTRAINT constellation_memory_spool_quarantine_form CHECK (
    (quarantined_at IS NULL AND quarantine_reason IS NULL)
    OR (quarantined_at IS NOT NULL AND quarantine_reason IS NOT NULL));

GRANT UPDATE (quarantined_at, quarantine_reason) ON constellation_memory_spool TO bazaar_app;

-- Repair of rows written before this migration: every row outside agents/<agent>/memory/ is a legacy company or project write. It was never
-- committed (the batch writer refused the whole batch with it), and a project row was never checked for membership, so it is set aside, kept
-- with its reason and visible, rather than replayed. Writes from now on carry agent_id and are checked by the tool.
UPDATE constellation_memory_spool
   SET quarantined_at = now(),
       quarantine_reason = 'Spooled before the tool refused it: a company or project write the batch writer could not commit.'
 WHERE quarantined_at IS NULL
   AND path !~ '^agents/[^/]+/memory/';
