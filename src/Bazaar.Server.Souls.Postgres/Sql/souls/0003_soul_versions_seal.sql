-- 0003: Seal soul_versions.preferences (docs/design/63-encrypted-data-folder.md section 9, class A; docs/design/61-sealed-storage.md;
-- DECISIONS-LOG round 30). common/ is frozen, so the table is altered from the souls namespace.
--
-- New rows hold the preferences as AES-256-GCM ciphertext (preferences_ct, preferences_nonce, preferences_key_id) and leave the plain
-- column NULL. Rows written before this migration keep their plain text and stay readable; the table is append-only for the runtime
-- role, so sealing them is a privileged backfill (a later change), not an application UPDATE. A row has exactly one of the two forms.

ALTER TABLE soul_versions
    ADD COLUMN preferences_ct     bytea NULL,
    ADD COLUMN preferences_nonce  bytea NULL,
    ADD COLUMN preferences_key_id uuid  NULL,
    ALTER COLUMN preferences DROP NOT NULL;

ALTER TABLE soul_versions DROP CONSTRAINT soul_versions_preferences_check;

ALTER TABLE soul_versions ADD CONSTRAINT soul_versions_preferences_form CHECK (
    (preferences IS NOT NULL AND preferences::jsonb IS NOT NULL AND preferences_ct IS NULL AND preferences_nonce IS NULL AND preferences_key_id IS NULL)
    OR (preferences IS NULL AND preferences_ct IS NOT NULL AND preferences_nonce IS NOT NULL AND preferences_key_id IS NOT NULL));
