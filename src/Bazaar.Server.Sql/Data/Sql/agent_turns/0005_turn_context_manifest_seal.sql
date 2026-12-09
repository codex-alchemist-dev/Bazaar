-- 0005: Seal turn.context_manifest (docs/design/63-encrypted-data-folder.md section 9, class A; doc 06 "Turn loop").
-- common/ is frozen, so the table is altered from the agent_turns namespace.
--
-- New turns hold the manifest as AES-256-GCM ciphertext (context_manifest_ct, context_manifest_nonce, context_manifest_key_id) and leave the
-- plain column NULL. Rows written before this migration keep their plain JSON until the privileged column backfill seals them. A row has
-- exactly one of the two forms. The plain column keeps its '{}' default, so an insert that names no manifest is still a valid plain row.

ALTER TABLE turn
    ADD COLUMN context_manifest_ct     bytea NULL,
    ADD COLUMN context_manifest_nonce  bytea NULL,
    ADD COLUMN context_manifest_key_id uuid  NULL,
    ALTER COLUMN context_manifest DROP NOT NULL;

ALTER TABLE turn ADD CONSTRAINT turn_context_manifest_form CHECK (
    (context_manifest IS NOT NULL AND context_manifest_ct IS NULL AND context_manifest_nonce IS NULL AND context_manifest_key_id IS NULL)
    OR (context_manifest IS NULL AND context_manifest_ct IS NOT NULL AND context_manifest_nonce IS NOT NULL AND context_manifest_key_id IS NOT NULL));
