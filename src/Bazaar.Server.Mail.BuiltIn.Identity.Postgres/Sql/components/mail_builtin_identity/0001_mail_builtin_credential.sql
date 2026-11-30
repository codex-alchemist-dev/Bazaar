-- Mailbox app credentials of the built-in mail server (docs/design/22-email-subsystem.md, WP9 "Mailbox auth port", PROPOSED).
-- Owner: component mail-builtin-identity-postgres (migration namespace mail_builtin_identity). Additive; no foreign key to the mail
-- core, so the module stays independent: the mailbox is named by address (lower case), and the listener re-checks that it is deliverable.
-- Only an HMAC-SHA256 of the secret is stored, never the secret: there is no plaintext column. A revoked row is kept for the audit trail.

CREATE TABLE mail_builtin_credential (
    id          uuid        PRIMARY KEY,
    domain      text        NOT NULL CHECK (domain <> '' AND domain = lower(domain)),
    local_part  text        NOT NULL CHECK (local_part <> '' AND local_part = lower(local_part)),
    label       text        NOT NULL CHECK (char_length(label) BETWEEN 1 AND 256),
    hash        bytea       NOT NULL CHECK (octet_length(hash) = 32),
    created_at  timestamptz NOT NULL,
    expires_at  timestamptz NULL CHECK (expires_at IS NULL OR expires_at > created_at),
    revoked_at  timestamptz NULL
);

CREATE INDEX mail_builtin_credential_live_idx ON mail_builtin_credential (domain, local_part) WHERE revoked_at IS NULL;
