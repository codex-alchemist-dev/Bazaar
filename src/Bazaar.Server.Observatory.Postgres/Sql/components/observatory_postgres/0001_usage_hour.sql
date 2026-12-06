-- usage_hour (docs/design/23-observatory-and-usage.md, Data and interfaces; Usage accounting). Owner: observatory-postgres.
-- Component migration 0001 in the observatory_postgres namespace (common is frozen). One row per agent, provider, model, identity
-- and UTC hour, rebuilt for the last two hours on each run of the observatory.usage_rollup job; older hours are final.
-- `errors` counts calls with status error; `estimated_calls` counts calls whose tokens were estimated, so estimates stay labelled
-- in rollups (doc 23). Cost is not stored: it is computed at read time from price_table. No foreign keys: usage history outlives
-- provider and agent edits. Unpartitioned in v1 [PROPOSED] (doc 04).

CREATE TABLE usage_hour (
    hour            timestamptz NOT NULL CHECK (date_trunc('hour', hour) = hour),
    agent_id        text        NOT NULL,
    provider_id     text        NOT NULL,
    model_id        text        NOT NULL,
    identity        text        NOT NULL CHECK (identity IN ('native', 'pooled')),
    calls           integer     NOT NULL CHECK (calls >= 0),
    input           bigint      NOT NULL CHECK (input >= 0),
    cache_write_5m  bigint      NOT NULL CHECK (cache_write_5m >= 0),
    cache_write_1h  bigint      NOT NULL CHECK (cache_write_1h >= 0),
    cache_read      bigint      NOT NULL CHECK (cache_read >= 0),
    output          bigint      NOT NULL CHECK (output >= 0),
    thinking        bigint      NOT NULL CHECK (thinking >= 0),
    errors          integer     NOT NULL CHECK (errors >= 0),
    estimated_calls integer     NOT NULL DEFAULT 0 CHECK (estimated_calls >= 0),
    updated_at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (hour, agent_id, provider_id, model_id, identity)
);

CREATE INDEX usage_hour_agent_idx ON usage_hour (agent_id, hour);

GRANT SELECT, INSERT, UPDATE, DELETE ON usage_hour TO bazaar_app;
