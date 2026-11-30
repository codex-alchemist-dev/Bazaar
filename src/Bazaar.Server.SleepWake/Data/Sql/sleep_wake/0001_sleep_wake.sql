-- SleepWake (docs/design/75-watchdog-and-sleep-wake.md section 5.10). Live sleep state is in memory; only policy, schedules and
-- transitions are persisted.
CREATE TABLE IF NOT EXISTS sleep_policy (
  service_id       text PRIMARY KEY,
  policy           text NOT NULL CHECK (policy IN ('never','idle_timeout','scheduled_only')),
  idle_timeout_s   integer,
  set_by           text NOT NULL,    -- Principal text
  set_at           timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS sleep_schedule (
  id             bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  service_id     text NOT NULL,
  kind           text NOT NULL CHECK (kind IN ('daily_at','interval','once')),
  spec           text NOT NULL,       -- 'HH:mm' + timezone, ISO-8601 duration, or an instant
  next_wake_at   timestamptz NOT NULL,
  enabled        boolean NOT NULL DEFAULT true,
  created_by     text NOT NULL        -- Principal text
);
CREATE INDEX IF NOT EXISTS sleep_schedule_due ON sleep_schedule (next_wake_at) WHERE enabled;

CREATE TABLE IF NOT EXISTS sleep_transition (
  id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  at          timestamptz NOT NULL DEFAULT now(),
  service_id  text NOT NULL,
  version     text,
  from_state  text NOT NULL,
  to_state    text NOT NULL,
  trigger     text NOT NULL,          -- idle, schedule, request, dependency, event, manual, selftest, guard_veto
  actor       text NOT NULL,          -- Principal text
  duration_ms integer
);
CREATE INDEX IF NOT EXISTS sleep_transition_service_at ON sleep_transition (service_id, at DESC);
