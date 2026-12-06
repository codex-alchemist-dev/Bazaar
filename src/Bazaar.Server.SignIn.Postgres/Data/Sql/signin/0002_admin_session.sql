-- Durable panel sessions (docs/design/51-web-admin-module.md Session and Shared session store, PROPOSED). Namespace "signin".
-- Owned by Bazaar.Server.SignIn.Postgres. Lets an admin sign-in survive a server restart and be shared with the separate bazaar-tui
-- process. Only the SHA-256 hash (64 lowercase hex characters) of the cookie value is stored, as the id, never the cookie. Capabilities
-- are not stored: the gate decides per request. No foreign keys leave this namespace.

CREATE TABLE admin_session (
    id              text        PRIMARY KEY CHECK (id ~ '^[0-9a-f]{64}$'),
    principal_id    uuid        NOT NULL,
    principal_kind  text        NOT NULL CHECK (principal_kind IN ('Human', 'Agent', 'Service')),
    device_id       uuid        NOT NULL,
    issued_at       timestamptz NOT NULL,
    last_seen       timestamptz NOT NULL,
    absolute_expiry timestamptz NOT NULL CHECK (absolute_expiry > issued_at)
);

-- Sweeps read by expiry.
CREATE INDEX admin_session_absolute_expiry ON admin_session (absolute_expiry);
