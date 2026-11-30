-- Hardware profiles (docs/design/74-hardware-probe-and-resource-ledger.md section 6.5). Component migration 0001 in the
-- hardware_probe namespace. No foreign keys into another component's tables. A profile is a device fingerprint: it is
-- shown to roles with hardware.view and redacted in telemetry (section 11). Disk serials are stored only as keyed hashes
-- inside the profile document, never as columns.

CREATE TABLE hardware_profile (
    device_id   text        NOT NULL CHECK (btrim(device_id) <> ''),
    version     integer     NOT NULL CHECK (version >= 1),
    detected_at timestamptz NOT NULL,
    device_class text       NOT NULL CHECK (device_class IN ('server', 'desktop', 'phone', 'tablet')),
    source      text        NOT NULL CHECK (btrim(source) <> ''),
    profile     jsonb       NOT NULL,
    provider_facts jsonb    NOT NULL DEFAULT '{}'::jsonb,
    PRIMARY KEY (device_id, version)
);

-- Operator tier pins per device and axis (section 5.3). Setting or clearing one is an audit event with a principal.
CREATE TABLE hardware_tier_override (
    device_id text NOT NULL,
    axis      text NOT NULL CHECK (axis IN ('compute', 'memory', 'graphics', 'accelerator', 'storage', 'virtualization')),
    tier      text NOT NULL CHECK (tier IN ('floor', 'light', 'standard', 'heavy', 'max')),
    PRIMARY KEY (device_id, axis)
);
