-- Work-life schedule and availability (docs/design/09-work-life-simulation.md, "Data and interfaces").
-- Namespace "work_life". Owned by Bazaar.Server.WorkLife.Postgres. Table ownership: doc 09 owns agent_schedule and availability
-- (DECISIONS-LOG round 1, C04). agent_id has no foreign key, so the namespace applies on its own, like presence.

-- One schedule per agent: the agent's IANA zone, weekly shifts, optional daily curfew and the cover agent. A new agent gets the
-- schedule.default_shift and schedule.default_curfew settings when it is first seen. shifts is an array of
-- {"days":"Mon-Fri","start":"09:00","end":"17:00"}; breaks is {"afterTokens":0,"windowHours":2,"lengthMin":20}; curfew is
-- {"start":"23:00","end":"07:00"} or null. version increases on every change.
CREATE TABLE agent_schedule (
    agent_id       uuid         PRIMARY KEY,
    tz             text         NOT NULL CHECK (btrim(tz) <> ''),
    shifts         jsonb        NOT NULL CHECK (jsonb_typeof(shifts) = 'array'),
    breaks         jsonb        NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(breaks) = 'object'),
    curfew         jsonb        NULL,
    cover_agent_id uuid         NULL,
    version        bigint       NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at     timestamptz  NOT NULL DEFAULT now(),
    updated_at     timestamptz  NOT NULL DEFAULT now()
);

-- One availability row per agent, written by the single scheduler (one writer, guarded by version). state is the machine state
-- (doc 09, "Availability states"). overlay and until carry a provider capacity block: the gateway reported that every allowed
-- candidate for the agent is blocked until then, so the agent is Resting (doc 06, "Lifecycle"). reason is the true cause, which
-- the owner always sees (doc 09, floor).
CREATE TABLE availability (
    agent_id   uuid         PRIMARY KEY,
    state      text         NOT NULL CHECK (state IN ('on_shift', 'draining', 'break', 'off', 'vacation')),
    overlay    text         NULL CHECK (overlay IN ('throttled', 'covered', 'ward')),
    until      timestamptz  NULL,
    reason     text         NOT NULL DEFAULT 'initial',
    version    bigint       NOT NULL DEFAULT 0 CHECK (version >= 0),
    updated_at timestamptz  NOT NULL DEFAULT now()
);
