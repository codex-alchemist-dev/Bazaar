-- 0003: Seal ryusei_trigger.spec (docs/design/63-encrypted-data-folder.md section 9, class A; doc 38 "Data model").
-- common/ is frozen, so the table is altered from the ryusei namespace.
--
-- New triggers hold the spec as AES-256-GCM ciphertext (spec_ct, spec_nonce, spec_key_id) and leave the plain column NULL. Rows written
-- before this migration keep their plain JSON until the privileged column backfill seals them (ColumnBackfill). A row has exactly one of
-- the two forms. The spec is read by trigger id only; no statement filters or orders on it.

ALTER TABLE ryusei_trigger
    ADD COLUMN spec_ct     bytea NULL,
    ADD COLUMN spec_nonce  bytea NULL,
    ADD COLUMN spec_key_id uuid  NULL,
    ALTER COLUMN spec DROP NOT NULL;

ALTER TABLE ryusei_trigger ADD CONSTRAINT ryusei_trigger_spec_form CHECK (
    (spec IS NOT NULL AND spec_ct IS NULL AND spec_nonce IS NULL AND spec_key_id IS NULL)
    OR (spec IS NULL AND spec_ct IS NOT NULL AND spec_nonce IS NOT NULL AND spec_key_id IS NOT NULL));
