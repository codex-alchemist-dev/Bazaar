-- 0001: Seal approval.payload and approval.target (docs/design/63-encrypted-data-folder.md section 9, class A; doc 15 "Approval flow").
--
-- Written rows hold each value as AES-256-GCM ciphertext (<col>_ct, <col>_nonce, <col>_key_id) and leave the plain column NULL. Rows written
-- before this migration keep their plain value until the privileged column backfill seals them (Bazaar.Server.ColumnSeal.Postgres
-- ColumnBackfill, specs on PostgresApprovalStore); the runtime role stays INSERT, SELECT and UPDATE. A row has exactly one form per column.
-- The target stays nullable: a row with no target has neither form's value and is valid.
-- common/ is frozen, so the file sits in the approval namespace. The seal is bound to the approval id and the asking agent.

ALTER TABLE approval
    ADD COLUMN payload_ct     bytea NULL,
    ADD COLUMN payload_nonce  bytea NULL,
    ADD COLUMN payload_key_id uuid  NULL,
    ADD COLUMN target_ct      bytea NULL,
    ADD COLUMN target_nonce   bytea NULL,
    ADD COLUMN target_key_id  uuid  NULL,
    ALTER COLUMN payload DROP NOT NULL;

ALTER TABLE approval ADD CONSTRAINT approval_payload_form CHECK (
    (payload IS NOT NULL AND payload_ct IS NULL AND payload_nonce IS NULL AND payload_key_id IS NULL)
    OR (payload IS NULL AND payload_ct IS NOT NULL AND payload_nonce IS NOT NULL AND payload_key_id IS NOT NULL));

ALTER TABLE approval ADD CONSTRAINT approval_target_form CHECK (
    (target_ct IS NULL AND target_nonce IS NULL AND target_key_id IS NULL)
    OR (target IS NULL AND target_ct IS NOT NULL AND target_nonce IS NOT NULL AND target_key_id IS NOT NULL));
