-- Company Memory decision chain: one table, decision_links(from_doc, to_doc, relation, status), as doc 25 names it (Company
-- Memory row: "a derived Postgres index rebuilt from the Vault"). Component migration 0003 in the company_memory namespace,
-- owned by Bazaar.Server.CompanyMemory.Postgres.
--
-- Two earlier files define a chain table, and both stay as applied history (never edited, never renumbered):
--   * Bazaar.Server.Sql company_memory/0001 creates decision_links with a vault_id column. No code writes or reads it.
--   * components/company_memory/0002 creates decision_link (singular), which PgDecisionLinkIndex uses.
-- This migration keeps the 0002 columns and key under the doc 25 name. It refuses to run if the 0001 table holds rows, because
-- nothing wrote it and a silent drop would lose data. It copies the 0002 rows over, then drops decision_link.
--
-- A derived index: every row is rebuilt from the Vault decision files, so a rebuild may drop and refill it.
-- Paths are Vault paths and have no foreign keys. from_doc is the newer decision and to_doc the one it replaces.

DO $$
DECLARE
    has_rows boolean;
BEGIN
    IF to_regclass('decision_links') IS NOT NULL THEN
        SELECT EXISTS (SELECT 1 FROM decision_links) INTO has_rows;
        IF has_rows THEN
            RAISE EXCEPTION 'decision_links holds rows from company_memory/0001, which no writer creates; clear or move them, then run again';
        END IF;
        DROP TABLE decision_links;
    END IF;
END $$;

CREATE TABLE decision_links (
    from_doc     text    NOT NULL CHECK (btrim(from_doc) <> ''),
    to_doc       text    NOT NULL CHECK (btrim(to_doc) <> ''),
    relation     text    NOT NULL CHECK (btrim(relation) <> ''),
    status       text    NULL,
    from_missing boolean NOT NULL,
    to_missing   boolean NOT NULL,
    PRIMARY KEY (from_doc, to_doc, relation)
);

CREATE INDEX decision_links_to_doc ON decision_links (to_doc);

GRANT SELECT, INSERT, DELETE ON decision_links TO bazaar_app;

-- Copy the 0002 rows (same columns and key, so nothing is reshaped), then drop the singular table. Guarded: a database that never
-- ran 0002 has no decision_link to copy from.
DO $$
BEGIN
    IF to_regclass('decision_link') IS NOT NULL THEN
        INSERT INTO decision_links (from_doc, to_doc, relation, status, from_missing, to_missing)
        SELECT from_doc, to_doc, relation, status, from_missing, to_missing
        FROM decision_link
        ON CONFLICT DO NOTHING;
        DROP TABLE decision_link;
    END IF;
END $$;
