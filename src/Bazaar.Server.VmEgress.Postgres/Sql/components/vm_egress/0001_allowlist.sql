-- Durable egress allowlist and kill-switch flag (docs/design/16-agent-vms-and-environments.md, "Durable allowlist store").
-- Owner: component vm-egress-postgres (migration namespace vm_egress). Approved rules only: a missing vm_egress_rules row means no
-- rules were ever approved. The block row carries the epoch that a release must match (compare-and-set), so a release cannot undo a newer block.

CREATE TABLE vm_egress_rules (
    agent_id              text        PRIMARY KEY CHECK (length(agent_id) BETWEEN 1 AND 128),
    allowed_destinations  text[]      NOT NULL,
    proxy_address         text        NOT NULL CHECK (length(proxy_address) BETWEEN 1 AND 64),
    proxy_port            integer     NOT NULL CHECK (proxy_port BETWEEN 0 AND 65535),
    updated_at            timestamptz NOT NULL
);

CREATE TABLE vm_egress_block (
    agent_id    text        PRIMARY KEY CHECK (length(agent_id) BETWEEN 1 AND 128),
    blocked     boolean     NOT NULL,
    epoch       bigint      NOT NULL CHECK (epoch >= 0),
    updated_at  timestamptz NOT NULL
);
