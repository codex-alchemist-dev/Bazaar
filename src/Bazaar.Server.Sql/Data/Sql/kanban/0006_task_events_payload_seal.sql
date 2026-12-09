-- 0006: Seal task_events.payload (docs/design/63-encrypted-data-folder.md section 9, "Columns that are queried inside a payload"; doc 12, Events).
-- common/ is frozen, so the table is altered from the kanban namespace.
--
-- SQL reads three fields of the payload (the Kanban deadline scan, project health, the export and the analytics collector), so they move into
-- plain structure columns (class E) that the writer fills beside the payload: from_state and to_state (a column name) and due_at (a due time).
-- None of them is sensitive. The rest of the payload, including the free-text reason, is sealed whole as AES-256-GCM ciphertext (payload_ct,
-- payload_nonce, payload_key_id) and the plain payload is left NULL. No statement filters on the reason, so it needs no blind index.
--
-- task_events is append-only (a trigger rejects UPDATE and DELETE even for the owner role), so this migration cannot copy the three fields
-- out of rows written before it, and the privileged backfill that seals their payload is a later step. Those rows keep their plain payload
-- and the readers fall back to it (COALESCE on the new column, then payload->>'from', 'to' or 'due_at'). A row has exactly one of the two
-- payload forms.

ALTER TABLE task_events
    ADD COLUMN from_state       text        NULL,
    ADD COLUMN to_state         text        NULL,
    ADD COLUMN due_at           timestamptz NULL,
    ADD COLUMN payload_ct       bytea       NULL,
    ADD COLUMN payload_nonce    bytea       NULL,
    ADD COLUMN payload_key_id   uuid        NULL,
    ALTER COLUMN payload DROP NOT NULL;

ALTER TABLE task_events ADD CONSTRAINT task_events_payload_form CHECK (
    (payload IS NOT NULL AND payload_ct IS NULL AND payload_nonce IS NULL AND payload_key_id IS NULL)
    OR (payload IS NULL AND payload_ct IS NOT NULL AND payload_nonce IS NOT NULL AND payload_key_id IS NOT NULL));
