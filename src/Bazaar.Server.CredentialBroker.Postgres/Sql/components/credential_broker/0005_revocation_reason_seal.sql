-- 0005: Seal broker_revocation.reason (docs/design/63-encrypted-data-folder.md section 9, class A; doc 48 section 10, PROPOSED).
--
-- New revocations hold the reason as AES-256-GCM ciphertext (reason_ct, reason_nonce, reason_key_id) and leave the plain column NULL, so the
-- column becomes nullable; its CHECK (reason <> '') still holds for a NULL. broker_revocation is append-only by trigger (broker_revocation_append_only
-- rejects UPDATE and DELETE even for the owner role), so rows written before this migration keep their plain text until the command's
-- append-only mode (`storage seal-backfill --table broker_revocation`) lifts that one row trigger inside each batch. A row has exactly one
-- of the two forms. Nothing in SQL reads inside the reason (lookups are by kind and subject_id).

ALTER TABLE broker_revocation
    ALTER COLUMN reason DROP NOT NULL,
    ADD COLUMN reason_ct     bytea NULL,
    ADD COLUMN reason_nonce  bytea NULL,
    ADD COLUMN reason_key_id uuid  NULL;

ALTER TABLE broker_revocation ADD CONSTRAINT broker_revocation_reason_form CHECK (
    (reason IS NOT NULL AND reason_ct IS NULL AND reason_nonce IS NULL AND reason_key_id IS NULL)
    OR (reason IS NULL AND reason_ct IS NOT NULL AND reason_nonce IS NOT NULL AND reason_key_id IS NOT NULL));
