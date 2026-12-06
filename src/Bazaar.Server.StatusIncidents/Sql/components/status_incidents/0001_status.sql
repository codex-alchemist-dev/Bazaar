-- Status incidents (docs/design/77-status-incidents-and-support.md section 16). Owner: component status-incidents.
-- Component migration 0001 in the status_incidents namespace (the kernel derives it from the id: dashes become underscores).
-- The snapshot holds no personal data. Internal references (source_ref, kodo_incident_ref) never leave the server.
-- status_incident_update rows are append-only except for the state column (publish and redact); the text and hash never change.

CREATE TABLE status_component (
    id            text    PRIMARY KEY CHECK (id ~ '^[a-z0-9][a-z0-9-]{0,63}$'),
    display_name  text    NOT NULL CHECK (length(display_name) BETWEEN 1 AND 120),
    sort_order    integer NOT NULL,
    enabled       boolean NOT NULL DEFAULT true
);

CREATE TABLE status_component_source (
    component_id text NOT NULL REFERENCES status_component (id),
    source_kind  text NOT NULL CHECK (source_kind IN ('kodo-category', 'manual')),
    source_ref   text NOT NULL,
    PRIMARY KEY (component_id, source_kind, source_ref)
);

CREATE TABLE status_component_override (
    id           bigserial   PRIMARY KEY,
    component_id text        NOT NULL REFERENCES status_component (id),
    state        text        NOT NULL CHECK (state IN ('operational', 'degraded', 'outage', 'maintenance')),
    reason       text        NOT NULL CHECK (length(reason) BETWEEN 1 AND 200),
    actor        text        NOT NULL,
    expires_at   timestamptz NOT NULL,
    created_at   timestamptz NOT NULL
);

CREATE TABLE status_component_sample (
    component_id text        NOT NULL,
    bucket       timestamptz NOT NULL,
    state        text        NOT NULL CHECK (state IN ('operational', 'degraded', 'outage', 'maintenance')),
    PRIMARY KEY (component_id, bucket)
);

CREATE TABLE status_incident (
    id                uuid        PRIMARY KEY,
    title             text        NOT NULL,
    phase             text        NOT NULL CHECK (phase IN ('investigating', 'identified', 'monitoring', 'resolved')),
    impact            text        NOT NULL CHECK (impact IN ('minor', 'major', 'critical')),
    state             text        NOT NULL CHECK (state IN ('draft', 'published', 'resolved', 'retracted')),
    origin            text        NOT NULL CHECK (origin IN ('user', 'agent', 'kodo-suggestion', 'policy')),
    kodo_incident_ref text        NULL,
    created_by        text        NOT NULL,
    created_at        timestamptz NOT NULL,
    published_at      timestamptz NULL,
    resolved_at       timestamptz NULL
);

CREATE TABLE status_incident_component (
    incident_id  uuid NOT NULL REFERENCES status_incident (id),
    component_id text NOT NULL REFERENCES status_component (id),
    PRIMARY KEY (incident_id, component_id)
);

CREATE TABLE status_incident_update (
    incident_id  uuid        NOT NULL REFERENCES status_incident (id),
    seq          integer     NOT NULL CHECK (seq >= 1),
    revision     integer     NOT NULL CHECK (revision >= 1),
    phase        text        NOT NULL CHECK (phase IN ('investigating', 'identified', 'monitoring', 'resolved')),
    message      text        NOT NULL,
    state        text        NOT NULL CHECK (state IN ('draft', 'published', 'redacted')),
    author       text        NOT NULL,
    created_at   timestamptz NOT NULL,
    content_hash bytea       NOT NULL,
    PRIMARY KEY (incident_id, seq, revision)
);

CREATE TABLE status_maintenance (
    id         uuid        PRIMARY KEY,
    title      text        NOT NULL,
    starts_at  timestamptz NOT NULL,
    ends_at    timestamptz NOT NULL CHECK (ends_at > starts_at),
    state      text        NOT NULL CHECK (state IN ('draft', 'published', 'cancelled')),
    created_by text        NOT NULL
);

CREATE TABLE status_maintenance_component (
    maintenance_id uuid NOT NULL REFERENCES status_maintenance (id),
    component_id   text NOT NULL REFERENCES status_component (id),
    PRIMARY KEY (maintenance_id, component_id)
);

CREATE TABLE status_snapshot (
    bundle_id    uuid        PRIMARY KEY,
    generated_at timestamptz NOT NULL,
    valid_until  timestamptz NOT NULL,
    content_hash bytea       NOT NULL,
    signature    bytea       NULL
);

CREATE TABLE status_sink_state (
    sink_id              text    PRIMARY KEY,
    last_bundle          uuid    NULL,
    last_success_at      timestamptz NULL,
    consecutive_failures integer NOT NULL DEFAULT 0,
    last_error_code      text    NULL
);
