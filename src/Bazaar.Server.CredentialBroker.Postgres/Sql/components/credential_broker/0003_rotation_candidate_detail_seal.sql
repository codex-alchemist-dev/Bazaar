-- 0003: Seal broker_rotation_candidate.detail (docs/design/63-encrypted-data-folder.md section 9, class A).
--
-- A written row holds the note as AES-256-GCM ciphertext (detail_ct, detail_nonce, detail_key_id) and leaves the plain column NULL. Rows written
-- before this migration keep their plain note until the privileged column backfill seals them (Bazaar.Server.ColumnSeal.Postgres ColumnBackfill, spec on
-- PostgresRotationCandidateLog); the runtime role stays SELECT, INSERT and UPDATE. A row has exactly one form. A candidate with no note has neither
-- (detail is nullable), which is valid. The 200 character limit on the plain column stays for old rows; the writer enforces it for the sealed form.
-- The seal is bound to the secret class and candidate id, so a moved row fails closed.

ALTER TABLE broker_rotation_candidate
    ADD COLUMN detail_ct     bytea NULL,
    ADD COLUMN detail_nonce  bytea NULL,
    ADD COLUMN detail_key_id uuid  NULL;

ALTER TABLE broker_rotation_candidate ADD CONSTRAINT broker_rotation_candidate_detail_form CHECK (
    (detail_ct IS NULL AND detail_nonce IS NULL AND detail_key_id IS NULL)
    OR (detail IS NULL AND detail_ct IS NOT NULL AND detail_nonce IS NOT NULL AND detail_key_id IS NOT NULL));
