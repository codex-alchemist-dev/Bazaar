-- WAG grant detail (docs/design/97-workload-authorization-grant.md items 3 and 4, docs/design/48-gap-decisions-security-identity.md section 10
-- "Grant shape", PROPOSED). Namespace credential_broker_wag_postgres. One row per grant id, joined to broker_agent_grant (created by the
-- credential_broker namespace). No foreign keys, and the runtime role never deletes a row. The row holds only public facts about an
-- authorization server and the owner-approved resource and scope lists; no secret, assertion or token is stored here.
CREATE TABLE broker_wag_grant_detail (
    grant_id          uuid        PRIMARY KEY,
    as_issuer         text        NOT NULL CHECK (as_issuer <> ''),
    token_endpoint    text        NOT NULL CHECK (token_endpoint <> ''),
    resources         jsonb       NOT NULL CHECK (jsonb_typeof(resources) = 'array'),
    scopes            jsonb       NOT NULL CHECK (jsonb_typeof(scopes) = 'array'),
    include_nickname  boolean     NOT NULL DEFAULT false,
    include_roles     boolean     NOT NULL DEFAULT false,
    written_at        timestamptz NOT NULL
);

GRANT SELECT, INSERT, UPDATE ON broker_wag_grant_detail TO bazaar_app;
