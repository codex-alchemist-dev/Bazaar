-- Skills tables (docs/design/99-skills-module.md section 3.5). Owner: skills component. Namespace skills.
-- Digests, states and grants only: the skill text lives in the Vault git repo, never here. Hash chains live only in Tabula.

CREATE TABLE skill (
    name        text        PRIMARY KEY CHECK (name ~ '^[a-z0-9][a-z0-9-]{0,63}$'),
    owner_scope text        NOT NULL DEFAULT 'company' CHECK (btrim(owner_scope) <> ''),
    created_at  timestamptz NOT NULL
);

CREATE TABLE skill_version (
    name                   text        NOT NULL REFERENCES skill (name),
    digest                 text        NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
    size_bytes             bigint      NOT NULL CHECK (size_bytes >= 0),
    source_trust           text        NOT NULL CHECK (source_trust IN ('owner', 'external', 'agent')),
    state                  text        NOT NULL CHECK (state IN ('quarantined', 'reviewed', 'approved', 'revoked')),
    description            text        NULL,
    approved_by            text        NULL,
    approved_signature_ref text        NULL,
    created_at             timestamptz NOT NULL,
    PRIMARY KEY (name, digest),
    -- An approval is bound to the digest and names who signed it.
    CHECK (state <> 'approved' OR (approved_by IS NOT NULL AND approved_signature_ref IS NOT NULL))
);

-- At most one approved version per skill: a new digest supersedes the old approval, it never adds to it.
CREATE UNIQUE INDEX skill_version_one_approved ON skill_version (name) WHERE state = 'approved';

-- No row means no skill visible to the agent: grants are off by default.
CREATE TABLE skill_grant (
    agent_id   uuid        NOT NULL,
    name       text        NOT NULL REFERENCES skill (name),
    granted_by text        NOT NULL CHECK (btrim(granted_by) <> ''),
    granted_at timestamptz NOT NULL,
    PRIMARY KEY (agent_id, name)
);

-- Approvals, revocations, loads and grants. Written in the same transaction as the state change it records.
CREATE TABLE skill_audit (
    id     bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name   text        NOT NULL,
    digest text        NOT NULL,
    action text        NOT NULL,
    actor  text        NOT NULL,
    at     timestamptz NOT NULL
);
CREATE INDEX skill_audit_name ON skill_audit (name, id);
