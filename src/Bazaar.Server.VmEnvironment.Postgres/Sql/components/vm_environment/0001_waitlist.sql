-- Durable environment convergence wait list (docs/design/16-agent-vms-and-environments.md, "Environment convergence", "Durable wait list", PROPOSED).
-- Owner: component vm-environment-postgres (migration namespace vm_environment). One row per agent whose VM pair the worker still has to start
-- and give its work share. agent_id carries no foreign key: the agent table belongs to another component.

CREATE TABLE vm_environment_waitlist (
    agent_id    uuid        PRIMARY KEY,
    passes      integer     NOT NULL DEFAULT 0 CHECK (passes >= 0),
    enqueued_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX vm_environment_waitlist_enqueued_idx ON vm_environment_waitlist (enqueued_at, agent_id);
