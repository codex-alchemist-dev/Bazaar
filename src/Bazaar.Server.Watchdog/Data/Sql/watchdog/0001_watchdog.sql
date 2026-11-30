-- Watchdog (docs/design/75-watchdog-and-sleep-wake.md section 5.10). Kicks are never written; only registrations,
-- transitions, versions seen and boot reports are.
CREATE TABLE IF NOT EXISTS watchdog_service (
  service_id        text PRIMARY KEY,
  module_id         text NOT NULL,
  instance_mode     text NOT NULL CHECK (instance_mode IN ('single','multi')),
  multi_reason      text,
  kick_interval_s   integer,
  timeout_s         integer,
  critical          boolean NOT NULL DEFAULT false,
  registered_at     timestamptz NOT NULL DEFAULT now(),
  CHECK (instance_mode = 'single' OR multi_reason IS NOT NULL)
);

CREATE TABLE IF NOT EXISTS watchdog_event (
  id            bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  at            timestamptz NOT NULL DEFAULT now(),
  service_id    text NOT NULL,
  instance_id   text,
  kind          text NOT NULL,       -- silent, recovered, unseen_expired, version_changed, retired, detector_stalled, registered
  version       text,
  silent_for_s  integer,
  actor         text NOT NULL        -- Principal text, kind:id
);
CREATE INDEX IF NOT EXISTS watchdog_event_service_at ON watchdog_event (service_id, at DESC);

CREATE TABLE IF NOT EXISTS watchdog_version_seen (
  service_id   text NOT NULL,
  instance_id  text NOT NULL,
  version      text NOT NULL,
  first_seen   timestamptz NOT NULL DEFAULT now(),
  last_seen    timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (service_id, instance_id, version)
);

CREATE TABLE IF NOT EXISTS watchdog_boot (
  boot_id      bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  started_at   timestamptz NOT NULL,
  finished_at  timestamptz,
  complete     boolean NOT NULL DEFAULT false,
  report       jsonb NOT NULL       -- BootReport (needs the Core boot hooks, doc 75 WP1)
);
