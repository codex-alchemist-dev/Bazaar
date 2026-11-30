-- identity/0003: the access-token signing key index (docs/design/14 "One secret store", DECISIONS-LOG round 44).
--
-- The key material (the KEK-wrapped key) lives in ISecretStore under the secret name signing-key.<dek id, 32 hex digits>. This
-- table keeps only what the secret store cannot list or order: which keys exist, which one is live, and when each retired. It holds
-- no key bytes. One live row per scope, so a second host that rotates at the same time loses on the unique index.

CREATE TABLE identity_signing_key (
    dek_id         uuid        PRIMARY KEY,
    scope          text        NOT NULL CHECK (scope <> ''),
    kek_id         text        NOT NULL CHECK (kek_id <> ''),
    created_at     timestamptz NOT NULL,
    retired_at     timestamptz NULL,
    key_cleared_at timestamptz NULL
);

CREATE UNIQUE INDEX identity_signing_key_one_live_idx ON identity_signing_key (scope) WHERE retired_at IS NULL;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'bazaar_app') THEN
        REVOKE ALL ON identity_signing_key FROM PUBLIC;
        GRANT SELECT, INSERT, UPDATE ON identity_signing_key TO bazaar_app;
    END IF;
END
$$;
