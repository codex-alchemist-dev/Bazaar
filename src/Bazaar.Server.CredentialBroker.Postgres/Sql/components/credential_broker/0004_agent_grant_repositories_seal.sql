-- 0004: Seal broker_agent_grant.repositories (docs/design/63-encrypted-data-folder.md section 9, class C).
--
-- A written row holds the JSON array of repository names as AES-256-GCM ciphertext (repositories_ct, repositories_nonce, repositories_key_id) and leaves
-- the plain column NULL. Rows written before this migration keep their plain array until the privileged column backfill seals them (spec on
-- PostgresAgentGrantStore); the runtime role stays SELECT, INSERT and UPDATE. A row has exactly one form.
-- No blind index: the table is only ever looked up by agent_id and service (both plain), and the repository check happens in C# after the row is opened.
-- The seal is bound to the grant id and the agent, so a moved row fails closed.

ALTER TABLE broker_agent_grant
    ADD COLUMN repositories_ct     bytea NULL,
    ADD COLUMN repositories_nonce  bytea NULL,
    ADD COLUMN repositories_key_id uuid  NULL,
    ALTER COLUMN repositories DROP NOT NULL;

ALTER TABLE broker_agent_grant ADD CONSTRAINT broker_agent_grant_repositories_form CHECK (
    (repositories IS NOT NULL AND repositories_ct IS NULL AND repositories_nonce IS NULL AND repositories_key_id IS NULL)
    OR (repositories IS NULL AND repositories_ct IS NOT NULL AND repositories_nonce IS NOT NULL AND repositories_key_id IS NOT NULL));
