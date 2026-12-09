-- 0004: lookup index for the sealed-storage anchor kept in the audit log (docs/design/61-sealed-storage.md "Audit-log anchor";
-- docs/design/48-gap-decisions-security-identity.md section 5.5a, PROPOSED).
--
-- The anchor appends seal.anchor.publish and seal.anchor.clear rows through the one audit writer and finds a scope's newest one on every
-- scope open. The partial index keeps that a short index scan however large the log grows. Rows are never rewritten.

CREATE INDEX audit_log_seal_anchor_scope_idx
    ON audit_log ((payload ->> 'scope'), seq DESC)
    WHERE kind IN ('seal.anchor.publish', 'seal.anchor.clear');
