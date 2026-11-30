-- Alerts (docs/design/96 section 5). One row per alert and an append-only history. Identifiers only: payload_ids holds ids, never
-- content. No foreign keys to other modules' tables; subject_ref is an opaque pointer to the producer's own record.
CREATE TABLE alert (
    alert_id         uuid        PRIMARY KEY,
    producer         text        NOT NULL CHECK (length(producer) BETWEEN 1 AND 100),
    kind             text        NOT NULL CHECK (length(kind) BETWEEN 1 AND 100),
    fingerprint      text        NOT NULL CHECK (length(fingerprint) BETWEEN 1 AND 300),
    tier_key         text        NOT NULL CHECK (length(tier_key) BETWEEN 1 AND 50),
    state            text        NOT NULL CHECK (state IN ('open', 'acknowledged', 'snoozed', 'resolved', 'expired')),
    subject_ref      text        NOT NULL CHECK (length(subject_ref) <= 300),
    payload_ids      jsonb       NOT NULL DEFAULT '{}'::jsonb,
    source_trust     text        NOT NULL CHECK (source_trust IN ('clean', 'soft', 'hard')),
    owning_role      text        NOT NULL DEFAULT 'owner',
    subject_owner_id text        NULL,
    opened_at        timestamptz NOT NULL,
    expires_at       timestamptz NULL,
    ack_by           text        NULL,
    ack_at           timestamptz NULL,
    resolved_at      timestamptz NULL,
    snoozed_until    timestamptz NULL,
    next_reminder_at timestamptz NULL,
    reminder_count   integer     NOT NULL DEFAULT 0 CHECK (reminder_count >= 0),
    last_raised_at   timestamptz NOT NULL
);

-- At most one live alert per fingerprint: the backstop for idempotent publish (the store maps the violation to a conflict).
CREATE UNIQUE INDEX alert_live_fingerprint_idx ON alert (fingerprint) WHERE state IN ('open', 'acknowledged', 'snoozed');
CREATE INDEX alert_live_idx ON alert (opened_at, alert_id) WHERE state IN ('open', 'acknowledged', 'snoozed');
CREATE INDEX alert_resolved_idx ON alert (resolved_at) WHERE resolved_at IS NOT NULL;

CREATE TABLE alert_event (
    alert_id   uuid        NOT NULL REFERENCES alert (alert_id) ON DELETE CASCADE,
    seq        bigint      GENERATED ALWAYS AS IDENTITY,
    kind       text        NOT NULL,
    actor_kind text        NOT NULL CHECK (actor_kind IN ('owner', 'human', 'agent', 'system')),
    actor_id   text        NOT NULL,
    at         timestamptz NOT NULL,
    detail     text        NULL,
    PRIMARY KEY (alert_id, seq)
);

-- History is append-only. Retention removes whole alerts (the cascade), never single events.
CREATE FUNCTION alert_event_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'alert_event is append-only';
END;
$$;

CREATE TRIGGER alert_event_no_update BEFORE UPDATE ON alert_event FOR EACH ROW EXECUTE FUNCTION alert_event_append_only();

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'bazaar_app') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON alert TO bazaar_app;
        GRANT SELECT, INSERT ON alert_event TO bazaar_app;
    END IF;
END
$$;
