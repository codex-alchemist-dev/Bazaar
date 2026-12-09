-- 0004: Seal turn_step.response (docs/design/63-encrypted-data-folder.md section 9, class A; doc 06 "Concurrency and recovery").
-- common/ is frozen, so the table is altered from the agent_turns namespace.
--
-- A completed step now holds its response as AES-256-GCM ciphertext (response_ct, response_nonce, response_key_id) and leaves the plain
-- column NULL. Rows written before this migration keep their plain JSON and stay readable until the privileged column backfill seals them
-- (Bazaar.Server.ColumnSeal.Postgres ColumnBackfill); the runtime role is unchanged. A row has at most one of the two forms (a pending step
-- has neither). The "completed has a response" rule now accepts either form.

ALTER TABLE turn_step
    ADD COLUMN response_ct     bytea NULL,
    ADD COLUMN response_nonce  bytea NULL,
    ADD COLUMN response_key_id uuid  NULL;

ALTER TABLE turn_step DROP CONSTRAINT turn_step_completed_has_response;

ALTER TABLE turn_step ADD CONSTRAINT turn_step_completed_has_response CHECK (
    status <> 'completed' OR ((response IS NOT NULL OR response_ct IS NOT NULL) AND completed_at IS NOT NULL));

ALTER TABLE turn_step ADD CONSTRAINT turn_step_response_form CHECK (
    (response_ct IS NULL AND response_nonce IS NULL AND response_key_id IS NULL)
    OR (response IS NULL AND response_ct IS NOT NULL AND response_nonce IS NOT NULL AND response_key_id IS NOT NULL));
