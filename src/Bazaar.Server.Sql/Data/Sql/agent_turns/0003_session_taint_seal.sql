-- 0003: Seal session_taint.sources (docs/design/63-encrypted-data-folder.md section 9, class A; doc 15 WP-TAINT).
--
-- New rows hold the sources as AES-256-GCM ciphertext (sources_ct, sources_nonce, sources_key_id) and leave the plain column NULL.
-- Rows written before this migration keep their plain JSON and stay readable. The table is append-only (a trigger rejects UPDATE and
-- DELETE even for the owner role), so those rows are not backfilled in place; the privileged step is a later change. A row has exactly one form.

ALTER TABLE session_taint
    ADD COLUMN sources_ct     bytea NULL,
    ADD COLUMN sources_nonce  bytea NULL,
    ADD COLUMN sources_key_id uuid  NULL,
    ALTER COLUMN sources DROP NOT NULL,
    ALTER COLUMN sources DROP DEFAULT;

ALTER TABLE session_taint DROP CONSTRAINT session_taint_sources_check;

ALTER TABLE session_taint ADD CONSTRAINT session_taint_sources_form CHECK (
    (sources IS NOT NULL AND jsonb_typeof(sources) = 'array' AND sources_ct IS NULL AND sources_nonce IS NULL AND sources_key_id IS NULL)
    OR (sources IS NULL AND sources_ct IS NOT NULL AND sources_nonce IS NOT NULL AND sources_key_id IS NOT NULL));
