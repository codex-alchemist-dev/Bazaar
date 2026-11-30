-- Guest nonce ledger (docs/design/16-agent-vms-and-environments.md, "Guest nonce", PROPOSED). Owner: component vm-guest-nonce
-- (migration namespace vm_guest_nonce). The component depends on vms, so the foreign key to environment_vm is allowed: the migration
-- runner applies component namespaces in dependency order (the core module's manifest must declare DependsOn "vms").
-- Only the SHA-256 hash of a nonce is stored, never the value: there is no plaintext column. One row per VM; a new issue replaces it.

CREATE TABLE vm_guest_nonce (
    vm_id       uuid        PRIMARY KEY REFERENCES environment_vm (id) ON DELETE CASCADE,
    hash        bytea       NOT NULL CHECK (octet_length(hash) = 32),
    issued_at   timestamptz NOT NULL,
    expires_at  timestamptz NOT NULL CHECK (expires_at > issued_at),
    consumed_at timestamptz NULL
);
