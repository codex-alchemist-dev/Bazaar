-- Per-Soul Constitution acknowledgement (docs/design/24-company-systems-core.md, Data and interfaces: constitution_ack; section 1
-- Onboarding and Propagation, PROPOSED). Component migration 0001 in the constitution namespace (common/ is frozen).
-- A Soul is active only while its latest row names the commit in force, so a new accepted commit re-requires every Soul's
-- acknowledgement. Rows are only ever added. No foreign keys: soul ids are owned by the Souls module (doc 07).
CREATE TABLE constitution_ack (
    soul_id             uuid        NOT NULL,
    soul_version        integer     NOT NULL CHECK (soul_version >= 1),
    constitution_commit char(40)    NOT NULL CHECK (constitution_commit ~ '^[0-9a-f]{40}$'),
    acked_at            timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (soul_id, soul_version, constitution_commit)
);

-- The gate reads the latest acknowledgement of one Soul.
CREATE INDEX constitution_ack_soul_idx ON constitution_ack (soul_id, acked_at DESC);

-- Roles are cluster-wide, so create only if missing (as in common 0001).
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'bazaar_app') THEN
        CREATE ROLE bazaar_app NOLOGIN;
    END IF;
EXCEPTION WHEN duplicate_object OR unique_violation THEN
    NULL;
END
$$;

GRANT SELECT, INSERT ON constitution_ack TO bazaar_app;
