-- Release records of the staged-ring rollout driver (docs/design/49-gap-decisions-operations.md section 6).
-- One row per build per channel. The ring-by-ring progress and the halt decision are stored as the JSON the driver wrote; the columns
-- beside them are what the update feed, the evaluation job and the fleet view query. revision rises by one on every save, so a stale
-- writer loses (compare and set). Status and ring words are checked here as well as in the driver.

CREATE TABLE rollout_release (
    release_id         text        PRIMARY KEY CHECK (char_length(release_id) BETWEEN 3 AND 128),
    version            text        NOT NULL CHECK (char_length(version) BETWEEN 1 AND 100),
    channel            text        NOT NULL CHECK (channel IN ('stable', 'beta', 'nightly', 'ltsc')),
    ring               text        NOT NULL CHECK (ring IN ('canary', 'early', 'broad')),
    status             text        NOT NULL CHECK (status IN ('candidate', 'rolling', 'halted', 'complete')),
    status_changed_at  timestamptz NOT NULL,
    halt_reason        text        NULL CHECK (halt_reason IS NULL OR char_length(halt_reason) <= 200),
    rollout_json       text        NOT NULL CHECK (char_length(rollout_json) BETWEEN 2 AND 65536),
    halt_decision_json text        NULL CHECK (halt_decision_json IS NULL OR char_length(halt_decision_json) <= 65536),
    halt_alerted       boolean     NOT NULL DEFAULT false,
    revision           bigint      NOT NULL CHECK (revision >= 1),
    created_at         timestamptz NOT NULL DEFAULT now(),
    CHECK ((status = 'halted') = (halt_reason IS NOT NULL))
);

CREATE INDEX rollout_release_version_idx ON rollout_release (version);

-- Builds the evaluation job looks at: rolling, or halted with the alert not yet delivered.
CREATE INDEX rollout_release_attention_idx ON rollout_release (status_changed_at) WHERE status = 'rolling' OR (status = 'halted' AND NOT halt_alerted);

-- The baseline build of a channel: the newest complete one.
CREATE INDEX rollout_release_complete_idx ON rollout_release (channel, status_changed_at DESC) WHERE status = 'complete';
