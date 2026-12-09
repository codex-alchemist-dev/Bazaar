-- 0002: Seal owner_recovery_event.payload (docs/design/63-encrypted-data-folder.md section 9, class A; doc 48 sections 7 and 7a).
--
-- New events hold the payload as AES-256-GCM ciphertext (payload_ct, payload_nonce, payload_key_id) and leave the plain column NULL, so the
-- column becomes nullable. owner_recovery_event is append-only by privilege only (bazaar_app has SELECT and INSERT, no trigger), so the
-- owner role the migrations and the seal backfill use may UPDATE it: rows written before this migration keep their plain JSON until
-- `storage seal-backfill --table owner_recovery_event` seals them. A row has exactly one of the two forms. Nothing in SQL reads inside the
-- payload (the case row carries state and members), so no plain structure column is split out. The audit hash chain does not cover this table.

ALTER TABLE owner_recovery_event
    ALTER COLUMN payload DROP NOT NULL,
    ADD COLUMN payload_ct     bytea NULL,
    ADD COLUMN payload_nonce  bytea NULL,
    ADD COLUMN payload_key_id uuid  NULL;

ALTER TABLE owner_recovery_event ADD CONSTRAINT owner_recovery_event_payload_form CHECK (
    (payload IS NOT NULL AND payload_ct IS NULL AND payload_nonce IS NULL AND payload_key_id IS NULL)
    OR (payload IS NULL AND payload_ct IS NOT NULL AND payload_nonce IS NOT NULL AND payload_key_id IS NOT NULL));
