-- The Issue Filer ledger (docs/design/70-issue-filer.md section 6.2). Migration namespace: issue_filer (not common/, which is frozen).
-- One row per decision, never updated or deleted. Correction is a new row. The redacted body is not stored, only its SHA-256.
-- Tamper evidence: each append also writes an audit entry (kind issuefiler.ledger.appended) carrying seq and digest, in the same transaction.
-- The audit log owns the hash chain (doc 48 section 5.5a, Cdax.Tabula); this table keeps no chain of its own.
-- No personal data: ids, codes, hashes and URLs of issues the install itself filed.

CREATE TABLE issue_ledger (
    seq              bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    at               timestamptz NOT NULL,
    fingerprint      text        NOT NULL CHECK (btrim(fingerprint) <> ''),
    signal_kind      text        NOT NULL CHECK (btrim(signal_kind) <> ''),
    source_id        text        NOT NULL CHECK (btrim(source_id) <> ''),
    event            text        NOT NULL CHECK (event IN (
                                     'received', 'held', 'refused', 'filed', 'commented', 'reopened', 'closed_seen',
                                     'deleted_seen', 'deduped_existing', 'deferred', 'consent_changed', 'sync_failed')),
    sink_id          text        NULL,
    destination      text        NULL,
    external_id      text        NULL,
    url              text        NULL,
    template_version text        NULL,
    reason           text        NULL,
    actor            text        NOT NULL CHECK (actor ~ '^(agent|user|service|system):[^:/[:space:]]+$'),
    detail_hash      bytea       NULL CHECK (detail_hash IS NULL OR octet_length(detail_hash) = 32),
    digest           bytea       NOT NULL CHECK (octet_length(digest) = 32)
);

-- An issue is filed once per fingerprint, sink and destination.
CREATE UNIQUE INDEX issue_ledger_filed_once ON issue_ledger (fingerprint, sink_id, destination) WHERE event = 'filed';
CREATE INDEX issue_ledger_fingerprint_idx ON issue_ledger (fingerprint, seq);
CREATE INDEX issue_ledger_event_idx ON issue_ledger (event, seq);

CREATE FUNCTION issue_ledger_reject_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'issue_ledger is append-only' USING ERRCODE = 'integrity_constraint_violation';
END;
$$;

CREATE TRIGGER issue_ledger_no_update_delete BEFORE UPDATE OR DELETE ON issue_ledger
    FOR EACH ROW EXECUTE FUNCTION issue_ledger_reject_change();
CREATE TRIGGER issue_ledger_no_truncate BEFORE TRUNCATE ON issue_ledger
    FOR EACH STATEMENT EXECUTE FUNCTION issue_ledger_reject_change();
