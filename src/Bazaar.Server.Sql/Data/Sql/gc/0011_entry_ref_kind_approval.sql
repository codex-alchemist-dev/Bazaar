-- 0011 (gc namespace): entry_ref accepts the `approval` kind (doc 01 "Attachments", PROPOSED 2026-12-13; doc 15 "Chat lines, note and revoke").
-- common/ is frozen, so the CHECK is replaced from the gc namespace. The constraint was created unnamed on the partitioned parent by common/0008.
ALTER TABLE entry_ref DROP CONSTRAINT IF EXISTS entry_ref_ref_kind_check;
ALTER TABLE entry_ref ADD CONSTRAINT entry_ref_ref_kind_check
    CHECK (ref_kind IN ('pr', 'task', 'vault_doc', 'gc', 'blob', 'decision', 'approval'));
