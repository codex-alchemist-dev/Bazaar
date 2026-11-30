-- Kodo incidents (docs/design/46-kodo-health-module.md section 16.3). One row per incident holds the record exactly as the Kodo codec wrote
-- it (body), with the few columns the store needs to find unsettled incidents and to refuse an older save: the save sequence, the phase,
-- and whether the freeze was released. Incident numbers come from a sequence, so they are sequential and never reused even when an incident
-- is never saved. The journal holds one row per incident event, in order; it is append only.

CREATE SEQUENCE kodo_incident_number_seq AS bigint MINVALUE 1 START 1;

CREATE TABLE kodo_incident (
    id              text        PRIMARY KEY CHECK (char_length(id) BETWEEN 1 AND 128),
    number          bigint      NOT NULL UNIQUE CHECK (number >= 1),
    sequence        bigint      NOT NULL CHECK (sequence >= 0),
    phase           text        NOT NULL CHECK (phase IN ('opened', 'frozen', 'investigating', 'recovering', 'resolved', 'closed')),
    freeze_released boolean     NOT NULL,
    body            bytea       NOT NULL CHECK (octet_length(body) BETWEEN 2 AND 262144),
    updated_at      timestamptz NOT NULL DEFAULT now()
);

-- Unsettled: active, or closed with the freeze not yet released.
CREATE INDEX kodo_incident_unsettled_idx ON kodo_incident (number) WHERE phase <> 'closed' OR NOT freeze_released;

CREATE TABLE kodo_incident_journal (
    incident_id text        NOT NULL CHECK (char_length(incident_id) BETWEEN 1 AND 128),
    sequence    bigint      NOT NULL CHECK (sequence >= 0),
    at_ticks    bigint      NOT NULL CHECK (at_ticks >= 0),
    kind        text        NOT NULL CHECK (char_length(kind) BETWEEN 1 AND 64),
    actor       text        NOT NULL CHECK (char_length(actor) BETWEEN 1 AND 128),
    detail      text        NOT NULL CHECK (char_length(detail) <= 512),
    PRIMARY KEY (incident_id, sequence, kind)
);
