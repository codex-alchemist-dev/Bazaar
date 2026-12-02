-- identity/0004: asymmetric signing keys (docs/design/14 "Asymmetric signing keys", PROPOSED, DECISIONS-LOG round 45).
--
-- One row per key version of a purpose (export, status, update). sealed_private_key is the private key sealed under the host KEK by
-- Module.Identity's IKeySealer (the KEK id is inside the sealed bytes); it is emptied (crypto-shred) when a rotation retires the version.
-- The public half is kept for good so old signatures and exports keep verifying. The primary key makes two hosts that create the same
-- version at the same time lose cleanly. There is no one-live index: a rotation inserts the new version before it retires the old one.

CREATE TABLE identity_asymmetric_key (
    purpose            text        NOT NULL CHECK (purpose <> ''),
    version            integer     NOT NULL CHECK (version >= 1),
    algorithm          smallint    NOT NULL CHECK (algorithm IN (1, 2)),
    public_key         bytea       NOT NULL CHECK (length(public_key) > 0),
    fingerprint        text        NOT NULL CHECK (fingerprint <> ''),
    sealed_private_key bytea       NOT NULL,
    created_at         timestamptz NOT NULL,
    retired_at         timestamptz NULL,
    PRIMARY KEY (purpose, version)
);

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'bazaar_app') THEN
        REVOKE ALL ON identity_asymmetric_key FROM PUBLIC;
        GRANT SELECT, INSERT, UPDATE, DELETE ON identity_asymmetric_key TO bazaar_app;
    END IF;
END
$$;
