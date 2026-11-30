-- Publisher key trust store (docs/design/48-gap-decisions-security-identity.md section 1, "Publisher keys are registered in the server
-- trust store with a publisher id, a key id and validity dates"; decision D9 in doc 42). Component migration 0001 in the
-- install_postgres namespace (the component id with dashes as underscores). No foreign keys: the table is read by the signature
-- verifier, not joined to other data.
--
--   * module_trusted_key: one row per publisher key the server trusts to sign modules. It holds the public key only (SubjectPublicKeyInfo
--     of an ECDSA P-256 key), the validity window, the revocation instant and the module id scopes the key may sign. No private key
--     is ever stored here. Ids are printable ASCII of at most 256 characters (doc 48 section 1, build detail).

CREATE TABLE module_trusted_key (
    key_id           text        PRIMARY KEY CHECK (key_id ~ '^[!-~]{1,256}$'),
    publisher_id     text        NOT NULL CHECK (publisher_id ~ '^[!-~]{1,256}$'),
    public_key_spki  bytea       NOT NULL CHECK (octet_length(public_key_spki) > 0),
    not_before       timestamptz NOT NULL,
    not_after        timestamptz NOT NULL CHECK (not_after > not_before),
    revoked_at       timestamptz,
    module_id_scopes text[]      NOT NULL DEFAULT '{}',
    created_at       timestamptz NOT NULL DEFAULT now()
);
