-- Seal constellation_memory_spool.content (docs/design/63-encrypted-data-folder.md section 9, class A; owner decision 2026-12-06).
-- New rows hold the content as AES-256-GCM ciphertext (content_ct, content_nonce, content_key_id) and leave the plain column NULL. The spool is
-- transient (a row is deleted once its batch commits to the Vault), so rows written before this migration drain on their own and need no backfill.
ALTER TABLE constellation_memory_spool
    ADD COLUMN content_ct     bytea NULL,
    ADD COLUMN content_nonce  bytea NULL,
    ADD COLUMN content_key_id uuid  NULL,
    ALTER COLUMN content DROP NOT NULL;

ALTER TABLE constellation_memory_spool ADD CONSTRAINT constellation_memory_spool_content_form CHECK (
    (content IS NOT NULL AND content_ct IS NULL AND content_nonce IS NULL AND content_key_id IS NULL)
    OR (content IS NULL AND content_ct IS NOT NULL AND content_nonce IS NOT NULL AND content_key_id IS NOT NULL));
