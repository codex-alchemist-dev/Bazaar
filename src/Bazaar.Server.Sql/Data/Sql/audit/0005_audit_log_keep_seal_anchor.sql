-- 0005: rows of kind seal.anchor.* are retention exempt (docs/design/61-sealed-storage.md "Audit-log anchor";
-- docs/design/48-gap-decisions-security-identity.md sections 5.2 and 5.5a, PROPOSED).
--
-- The sealed-storage anchor lives in these rows. A pruned anchor row reads as "no anchor remembers the scope", which weakens rollback
-- detection, so no retention job may remove one. common/0004 already makes audit_log append-only; a future pruner must relax that
-- guard on purpose (DISABLE TRIGGER, a DDL act). These second triggers are separate, named for the exemption, and do not depend on
-- the first: a pruner that relaxes audit_log_no_update_or_delete still cannot delete, change or truncate away an anchor row.
-- A test (AuditRetentionGuardTests) pins both triggers as present and enabled.

CREATE FUNCTION audit_log_keep_seal_anchor() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit_log rows of kind seal.anchor.* are retention exempt: % refused', TG_OP
        USING ERRCODE = 'insufficient_privilege';
END
$$;

CREATE TRIGGER audit_log_keep_seal_anchor
    BEFORE UPDATE OR DELETE ON audit_log
    FOR EACH ROW
    WHEN (left(OLD.kind, 12) = 'seal.anchor.')
    EXECUTE FUNCTION audit_log_keep_seal_anchor();

CREATE TRIGGER audit_log_keep_seal_anchor_truncate
    BEFORE TRUNCATE ON audit_log
    FOR EACH STATEMENT
    EXECUTE FUNCTION audit_log_keep_seal_anchor();
