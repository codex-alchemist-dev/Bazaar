-- price_table (docs/design/23-observatory-and-usage.md, Data and interfaces; Usage accounting). Owner: gateway-catalogue-postgres.
-- Component migration 0001 in the gateway_catalogue_postgres namespace (common is frozen). Dated, append-only prices in USD per
-- million tokens: repricing adds a row with a later valid_from and never edits history, so cost can be computed at read time.
-- usd_per_mtok holds {"input","output"} and optionally {"cache_read","cache_write_5m","cache_write_1h"}; absent cache rates take the
-- documented defaults in the loader. valid_to stays NULL: a later valid_from supersedes the row. No foreign keys: models are
-- named, not owned, here (a price may exist before its model is in the catalogue).

CREATE TABLE price_table (
    version       text        NOT NULL CHECK (length(version) BETWEEN 1 AND 128),
    provider_id   text        NOT NULL CHECK (length(provider_id) BETWEEN 1 AND 128),
    model_id      text        NOT NULL CHECK (length(model_id) BETWEEN 1 AND 256),
    valid_from    date        NOT NULL,
    valid_to      date        NULL CHECK (valid_to IS NULL OR valid_to > valid_from),
    usd_per_mtok  jsonb       NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (version, provider_id, model_id, valid_from)
);

CREATE INDEX price_table_lookup_idx ON price_table (provider_id, model_id, valid_from);

GRANT SELECT, INSERT ON price_table TO bazaar_app;
