-- 0002 (approval namespace): chat link, note and the `revoked` status (doc 15 "Chat lines, note and revoke", PROPOSED 2026-12-13).
--
--   gc_id  the GC the asking turn ran in, so the filed and decided lines (and the `approval` attachment) land in that chat. NULL for a request
--          with no chat (module enqueue, push gate). No foreign key: the approval table is not tied to the GC tables.
--   note   a short reason the card shows beside the arguments (a hook's reason or the policy reason). System text, never model text.
--   status `revoked`: an approved, unused grant the owner withdrew with a signed Deny over the same hash and expiry.
ALTER TABLE approval
    ADD COLUMN gc_id uuid NULL,
    ADD COLUMN note  text NULL CHECK (note IS NULL OR char_length(note) <= 300);

ALTER TABLE approval DROP CONSTRAINT IF EXISTS approval_status_check;
ALTER TABLE approval ADD CONSTRAINT approval_status_check
    CHECK (status IN ('pending', 'approved', 'denied', 'expired', 'consumed', 'revoked'));

-- A revoked row keeps the owner's signature (the Deny decision) and the time it was withdrawn.
ALTER TABLE approval DROP CONSTRAINT IF EXISTS approval_decided_has_signature;
ALTER TABLE approval ADD CONSTRAINT approval_decided_has_signature CHECK (
    status NOT IN ('approved', 'denied', 'consumed', 'revoked') OR (decided_at IS NOT NULL AND signature IS NOT NULL));
