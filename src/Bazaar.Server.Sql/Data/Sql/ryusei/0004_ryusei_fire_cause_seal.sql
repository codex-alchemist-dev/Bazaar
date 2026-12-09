-- 0004: Seal ryusei_fire.cause (docs/design/63-encrypted-data-folder.md section 9, class A; doc 38 "Data model").
-- common/ is frozen, so the table is altered from the ryusei namespace.
--
-- New fires hold the cause as AES-256-GCM ciphertext (cause_ct, cause_nonce, cause_key_id) and leave the plain column NULL. ryusei_fire is
-- append-only (a trigger rejects UPDATE and DELETE even for the owner role), so rows written before this migration keep their plain JSON and
-- are not backfilled in place; sealing them needs a privileged step that lifts the trigger, which is a later change. A fire has at most one
-- of the two forms (a fire with no cause has neither).

ALTER TABLE ryusei_fire
    ADD COLUMN cause_ct     bytea NULL,
    ADD COLUMN cause_nonce  bytea NULL,
    ADD COLUMN cause_key_id uuid  NULL;

ALTER TABLE ryusei_fire ADD CONSTRAINT ryusei_fire_cause_form CHECK (
    (cause_ct IS NULL AND cause_nonce IS NULL AND cause_key_id IS NULL)
    OR (cause IS NULL AND cause_ct IS NOT NULL AND cause_nonce IS NOT NULL AND cause_key_id IS NOT NULL));
