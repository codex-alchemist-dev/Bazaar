-- Resource pools and leases (docs/design/74-hardware-probe-and-resource-ledger.md section 6.5). Component migration 0001 in the
-- resource_ledger namespace. No foreign keys into another component's tables. A lapsed lease is a row in a terminal state, never
-- revived: refresh updates only rows whose state is 'active'.

CREATE TABLE resource_pool (
    kind        text    NOT NULL CHECK (kind IN ('vram_mb', 'ram_mb', 'vcpu', 'vm_slot', 'npu_session', 'disk_mb')),
    device_key  text    NOT NULL CHECK (btrim(device_key) <> ''),
    capacity    bigint  NOT NULL CHECK (capacity >= 0),
    headroom    bigint  NOT NULL DEFAULT 0 CHECK (headroom >= 0),
    overcommit  numeric(6, 2) NOT NULL DEFAULT 1.0 CHECK (overcommit >= 1.0),
    fence       bigint  NOT NULL DEFAULT 0 CHECK (fence >= 0),
    source      text    NOT NULL DEFAULT 'operator',
    updated_at  timestamptz NOT NULL,
    PRIMARY KEY (kind, device_key)
);

CREATE TABLE resource_lease (
    lease_id     uuid        PRIMARY KEY,
    kind         text        NOT NULL,
    device_key   text        NOT NULL,
    units        bigint      NOT NULL CHECK (units > 0),
    holder       text        NOT NULL CHECK (btrim(holder) <> ''),
    mode         text        NOT NULL CHECK (mode IN ('exclusive', 'shared')),
    state        text        NOT NULL CHECK (state IN ('active', 'unconfirmed', 'released', 'expired', 'force_released', 'lapsed')),
    fence        bigint      NOT NULL CHECK (fence >= 1),
    idempotency_key text,
    granted_at   timestamptz NOT NULL,
    expires_at   timestamptz NOT NULL,
    ended_at     timestamptz,
    end_reason   text,
    FOREIGN KEY (kind, device_key) REFERENCES resource_pool (kind, device_key)
);

CREATE UNIQUE INDEX resource_lease_idempotency ON resource_lease (idempotency_key) WHERE idempotency_key IS NOT NULL;
CREATE INDEX resource_lease_live ON resource_lease (kind, device_key) WHERE state IN ('active', 'unconfirmed');
CREATE INDEX resource_lease_expiry ON resource_lease (expires_at) WHERE state = 'active';
