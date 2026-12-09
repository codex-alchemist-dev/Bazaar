-- Credential broker durable state (docs/design/48-gap-decisions-security-identity.md section 10, PROPOSED). Namespace credential_broker.
-- No foreign keys. The runtime role never deletes a row in any of these tables.

-- What one agent may be leased for one service. Written only through IAgentGrantAdmin with an owner approval id. A change retires the
-- current row (revoked_at) and inserts a new one, so history stays. One active grant per agent and service. Owner-class never.
CREATE TABLE broker_agent_grant (
    grant_id          uuid        PRIMARY KEY,
    agent_id          text        NOT NULL CHECK (agent_id <> ''),
    service           text        NOT NULL CHECK (service <> ''),
    credential_kind   text        NOT NULL CHECK (credential_kind IN ('providerkey', 'appkey', 'oauth', 'cookie', 'ssh', 'totp', 'recovery')),
    installation_id   bigint      NOT NULL CHECK (installation_id >= 0),
    repositories      jsonb       NOT NULL CHECK (jsonb_typeof(repositories) = 'array'),
    permissions       jsonb       NOT NULL CHECK (jsonb_typeof(permissions) = 'object'),
    granted_at        timestamptz NOT NULL,
    granted_approval  uuid        NOT NULL,
    revoked_at        timestamptz,
    revoked_approval  uuid,
    CHECK ((revoked_at IS NULL) = (revoked_approval IS NULL))
);

CREATE UNIQUE INDEX broker_agent_grant_active ON broker_agent_grant (agent_id, service) WHERE revoked_at IS NULL;

-- One lease or one secret revoked. Append-only: rows are never updated or deleted.
CREATE TABLE broker_revocation (
    revocation_id  bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    kind           text        NOT NULL CHECK (kind IN ('lease', 'secret')),
    subject_id     uuid        NOT NULL,
    revoked_at     timestamptz NOT NULL,
    reason         text        NOT NULL CHECK (reason <> ''),
    UNIQUE (kind, subject_id)
);

CREATE FUNCTION broker_revocation_refuse_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'broker_revocation is append-only' USING ERRCODE = '23514';
END;
$$;

CREATE TRIGGER broker_revocation_append_only
    BEFORE UPDATE OR DELETE ON broker_revocation
    FOR EACH ROW EXECUTE FUNCTION broker_revocation_refuse_change();

CREATE TRIGGER broker_revocation_no_truncate
    BEFORE TRUNCATE ON broker_revocation
    FOR EACH STATEMENT EXECUTE FUNCTION broker_revocation_refuse_change();

-- The last successful rotation per secret class, so the schedule survives a restart.
CREATE TABLE broker_rotation_state (
    secret_class      text        PRIMARY KEY CHECK (secret_class <> ''),
    last_rotated_at   timestamptz NOT NULL
);

GRANT SELECT, INSERT, UPDATE ON broker_agent_grant TO bazaar_app;
GRANT SELECT, INSERT ON broker_revocation TO bazaar_app;
GRANT SELECT, INSERT, UPDATE ON broker_rotation_state TO bazaar_app;
