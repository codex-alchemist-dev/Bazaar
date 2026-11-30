-- Hardware drift events (docs/design/74-hardware-probe-and-resource-ledger.md sections 6.5 and 8). The fingerprint is device
-- class, drift kind and facet, never a serial or hostname, so an issue filer can dedupe across installs.

CREATE TABLE hardware_drift_event (
    event_id     uuid        PRIMARY KEY,
    device_id    text        NOT NULL,
    kind         text        NOT NULL CHECK (kind IN ('device_added', 'device_removed', 'attribute_changed', 'driver_changed',
                                                      'virtualization_changed', 'source_changed', 'probe_degraded')),
    severity     text        NOT NULL CHECK (severity IN ('info', 'warn', 'error')),
    subject      text        NOT NULL,
    detail       text        NOT NULL,
    fingerprint  text        NOT NULL,
    detected_at  timestamptz NOT NULL,
    acknowledged_at timestamptz NULL
);

CREATE INDEX hardware_drift_event_open ON hardware_drift_event (detected_at) WHERE acknowledged_at IS NULL;
