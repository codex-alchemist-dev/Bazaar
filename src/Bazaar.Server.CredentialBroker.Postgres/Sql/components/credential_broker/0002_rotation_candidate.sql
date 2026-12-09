-- Durable staged rotation candidates (docs/design/48-gap-decisions-security-identity.md section 10, PROPOSED). Namespace credential_broker.
-- A candidate that is staged but not yet activated is recorded here so a restart finishes or rolls back the rotation instead of forgetting it.
-- No secret value is ever stored: a candidate key is held only where its class already keeps keys (the secret store, the KEK provider).
-- detail is a short secret-free note (for example the KEK provider kind of a candidate KEK, or 'waiting for upload'). No foreign keys.
CREATE TABLE broker_rotation_candidate (
    secret_class  text        NOT NULL CHECK (secret_class <> ''),
    candidate_id  text        NOT NULL CHECK (candidate_id <> ''),
    state         text        NOT NULL CHECK (state IN ('staged', 'testing', 'activated', 'discarded')),
    detail        text        CHECK (detail IS NULL OR char_length(detail) <= 200),
    created_at    timestamptz NOT NULL,
    updated_at    timestamptz NOT NULL,
    PRIMARY KEY (secret_class, candidate_id)
);

CREATE INDEX broker_rotation_candidate_open ON broker_rotation_candidate (secret_class, created_at) WHERE state IN ('staged', 'testing');
CREATE INDEX broker_rotation_candidate_activated ON broker_rotation_candidate (secret_class, updated_at DESC) WHERE state = 'activated';

GRANT SELECT, INSERT, UPDATE ON broker_rotation_candidate TO bazaar_app;
