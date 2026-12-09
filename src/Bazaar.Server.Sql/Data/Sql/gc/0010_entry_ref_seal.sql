-- 0010 (gc namespace): Seal entry_ref.snapshot (docs/design/63-encrypted-data-folder.md section 9, class A, "Columns that are queried inside a payload").
-- common/ is frozen, so the table is altered from the gc namespace.
--
-- The blob reference graph filters on the snapshot's media type in SQL, so that one field moves into its own plain column, media_type (class E,
-- structure: a media type such as image/png names no person and no content). It is written beside the snapshot. The rest of the snapshot is sealed
-- as AES-256-GCM ciphertext (snapshot_ct, snapshot_nonce, snapshot_key_id) and the plain column is left NULL, so the plain column stops being NOT NULL.
-- A row has exactly one of the two forms.
--
-- entry_ref is append-only (a trigger rejects UPDATE and DELETE even for the owner role), so rows written before this migration keep their plain
-- snapshot and their media type is not copied into media_type here: the reader falls back to snapshot ->> 'mediaType' for a row whose media_type is NULL.
-- Sealing the old rows needs a privileged step that lifts the trigger, which is a later change (the same as ryusei_fire.cause).

ALTER TABLE entry_ref
    ADD COLUMN media_type        text  NULL,
    ADD COLUMN snapshot_ct       bytea NULL,
    ADD COLUMN snapshot_nonce    bytea NULL,
    ADD COLUMN snapshot_key_id   uuid  NULL;

ALTER TABLE entry_ref ALTER COLUMN snapshot DROP NOT NULL;

ALTER TABLE entry_ref ADD CONSTRAINT entry_ref_snapshot_form CHECK (
    (snapshot IS NOT NULL AND snapshot_ct IS NULL AND snapshot_nonce IS NULL AND snapshot_key_id IS NULL)
    OR (snapshot IS NULL AND snapshot_ct IS NOT NULL AND snapshot_nonce IS NOT NULL AND snapshot_key_id IS NOT NULL));
