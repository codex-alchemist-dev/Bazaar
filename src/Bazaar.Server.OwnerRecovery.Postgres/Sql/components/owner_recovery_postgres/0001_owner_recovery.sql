-- Owner recovery quorum stores (docs/design/48-gap-decisions-security-identity.md sections 7 and 7a). Component migration 0001 in the
-- owner_recovery_postgres namespace. Needs the remote namespace first (human, device, approval_key, passkey_credential,
-- refresh_credential) and device_enrolment (biometric_credential); the component declares both in its manifest.
--
--   * owner_recovery_case: one row per recovery attempt. At most one case is open (not Completed or Cancelled) at a time.
--     revision is the optimistic-concurrency counter; nonce is the per-case value the hardware-key challenge is built from.
--   * owner_recovery_event: append-only audit rows of a case. bazaar_app gets no UPDATE or DELETE.
--   * owner_recovery_member: registered backup-owner FIDO2 credentials.
--   * owner_recovery_quorum: the single saved policy row and its member ids.

CREATE TABLE owner_recovery_case (
    case_id           text        PRIMARY KEY CHECK (length(case_id) BETWEEN 1 AND 200),
    state             text        NOT NULL CHECK (state IN ('Initiated', 'Waiting', 'ReadyToComplete', 'Completed', 'Cancelled')),
    policy_n          integer     NOT NULL CHECK (policy_n >= 1),
    policy_k          integer     NOT NULL CHECK (policy_k >= 1 AND policy_k <= policy_n),
    policy_lock_hours double precision NOT NULL CHECK (policy_lock_hours > 0),
    initiated_by      text        NOT NULL CHECK (length(initiated_by) > 0),
    initiated_at      timestamptz NOT NULL,
    lock_ends_at      timestamptz,
    accepted_members  text[]      NOT NULL DEFAULT '{}',
    nonce             bytea       NOT NULL CHECK (octet_length(nonce) >= 16),
    revision          bigint      NOT NULL DEFAULT 1 CHECK (revision >= 1)
);

-- At most one open case: every open row maps to the same index key, so a second one violates uniqueness.
CREATE UNIQUE INDEX owner_recovery_case_one_open ON owner_recovery_case ((true)) WHERE state NOT IN ('Completed', 'Cancelled');

CREATE TABLE owner_recovery_event (
    case_id text        NOT NULL REFERENCES owner_recovery_case (case_id),
    seq     integer     NOT NULL CHECK (seq >= 1),
    kind    text        NOT NULL CHECK (length(kind) > 0),
    payload text        NOT NULL,
    at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (case_id, seq)
);

CREATE TABLE owner_recovery_member (
    credential_id bytea  PRIMARY KEY CHECK (octet_length(credential_id) BETWEEN 1 AND 1024),
    member_id     text   NOT NULL CHECK (length(member_id) > 0),
    cose_key      bytea  NOT NULL CHECK (octet_length(cose_key) > 0),
    sign_count    bigint NOT NULL DEFAULT 0 CHECK (sign_count BETWEEN 0 AND 4294967295)
);

CREATE INDEX owner_recovery_member_member ON owner_recovery_member (member_id);

CREATE TABLE owner_recovery_quorum (
    singleton  boolean          PRIMARY KEY DEFAULT true CHECK (singleton),
    n          integer          NOT NULL CHECK (n >= 1),
    k          integer          NOT NULL CHECK (k >= 1 AND k <= n),
    lock_hours double precision NOT NULL CHECK (lock_hours > 0),
    member_ids text[]           NOT NULL
);

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'bazaar_app') THEN
        GRANT SELECT, INSERT, UPDATE ON owner_recovery_case TO bazaar_app;
        -- Append-only: no UPDATE, no DELETE.
        GRANT SELECT, INSERT ON owner_recovery_event TO bazaar_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON owner_recovery_member, owner_recovery_quorum TO bazaar_app;
        -- The device revoker sets revocation columns only; rows are never deleted.
        GRANT SELECT ON device, approval_key, passkey_credential, refresh_credential, biometric_credential TO bazaar_app;
        GRANT UPDATE (revoked_at) ON device, approval_key, passkey_credential TO bazaar_app;
        GRANT UPDATE (retired_at) ON refresh_credential TO bazaar_app;
        GRANT UPDATE (revoked_at) ON biometric_credential TO bazaar_app;
    END IF;
END
$$;
