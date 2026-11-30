-- 0007: Seal community_action.body (docs/design/63-encrypted-data-folder.md section 9, class A; docs/design/36 "Data and interfaces").
--
-- New rows hold the body as AES-256-GCM ciphertext (body_ct, body_nonce, body_key_id) and leave the plain column NULL. Rows written before this
-- migration keep their plain text until the privileged column backfill seals them (Bazaar.Server.ColumnSeal.Postgres ColumnBackfill); the
-- runtime role stays INSERT and SELECT only. A row has at most one of the two forms. The body hash (body_sha256) is unchanged and stays plain:
-- it is the row key of the seal context and the audit entry carries it.

ALTER TABLE community_action
    ADD COLUMN body_ct     bytea NULL,
    ADD COLUMN body_nonce  bytea NULL,
    ADD COLUMN body_key_id uuid  NULL;

ALTER TABLE community_action ADD CONSTRAINT community_action_body_form CHECK (
    (body_ct IS NULL AND body_nonce IS NULL AND body_key_id IS NULL)
    OR (body IS NULL AND body_ct IS NOT NULL AND body_nonce IS NOT NULL AND body_key_id IS NOT NULL AND body_sha256 IS NOT NULL));
