-- 0002 (component sign-in-webauthn): one passkey table. The legacy Fido2-based passkey_credential table (common/remote 0001) is
-- copied into webauthn_credential, the single table of the Cdax IPasskeyCredentialStore port, and then left in place.
--
-- The legacy public_key is a COSE_Key for ES256 (P-256), always the same 77 bytes:
--   a5 01 02 03 26 20 01 21 58 20 <x: 32 bytes> 22 58 20 <y: 32 bytes>
-- It becomes SubjectPublicKeyInfo DER: the fixed 26-byte P-256 header, then 04 || x || y (91 bytes). Rows that do not have that
-- layout, or whose credential id or sign count the new table would refuse, are skipped rather than failing the migration.
-- Each migrated row gets its own device id and the label 'migrated passkey'. Rows already present (same id or credential id) are
-- left alone. Nothing is dropped.

DO $$
BEGIN
    IF to_regclass('passkey_credential') IS NOT NULL THEN
        INSERT INTO webauthn_credential (id, principal_id, device_id, credential_id, public_key, sign_count, label, created_at, revoked_at)
        SELECT c.id,
               c.human_id,
               gen_random_uuid(),
               c.credential_id,
               '\x3059301306072a8648ce3d020106082a8648ce3d030107034200'::bytea
                   || '\x04'::bytea
                   || substring(c.public_key FROM 11 FOR 32)
                   || substring(c.public_key FROM 46 FOR 32),
               c.sign_count,
               'migrated passkey',
               now(),
               c.revoked_at
        FROM passkey_credential c
        WHERE octet_length(c.public_key) = 77
          AND substring(c.public_key FROM 1 FOR 10) = '\xa5010203262001215820'::bytea
          AND substring(c.public_key FROM 43 FOR 3) = '\x225820'::bytea
          AND octet_length(c.credential_id) BETWEEN 16 AND 1023
          AND c.sign_count BETWEEN 0 AND 4294967295
        ON CONFLICT DO NOTHING;
    END IF;
END
$$;
