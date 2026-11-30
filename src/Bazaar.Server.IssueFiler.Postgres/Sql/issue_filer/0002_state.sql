-- Issue Filer state tables (docs/design/70-issue-filer.md section 6.5). Namespace issue_filer.
-- issue_group is the projection for non-crash signals; crash groups stay in crash_group (doc 43).
-- issue_hold keeps an already-redacted body only while an item waits; the body is blanked when the hold is decided or expires.

CREATE TABLE issue_group (
    fingerprint        text        PRIMARY KEY CHECK (btrim(fingerprint) <> ''),
    signal_kind        text        NOT NULL CHECK (btrim(signal_kind) <> ''),
    scope_kind         text        NOT NULL CHECK (btrim(scope_kind) <> ''),
    scope_id           text        NOT NULL,
    occurrence_count   bigint      NOT NULL DEFAULT 1 CHECK (occurrence_count >= 1),
    first_seen_at      timestamptz NOT NULL,
    last_seen_at       timestamptz NOT NULL,
    first_seen_version text        NULL,
    last_seen_version  text        NULL,
    last_comment_date  date        NULL,
    status             text        NOT NULL DEFAULT 'open' CHECK (status IN ('open', 'filing_deferred', 'resolved_in', 'ignored'))
);
CREATE INDEX issue_group_deferred_idx ON issue_group (first_seen_at, fingerprint) WHERE status = 'filing_deferred';

CREATE TABLE issue_ref (
    fingerprint      text        NOT NULL,
    sink_id          text        NOT NULL,
    destination      text        NOT NULL,
    external_id      text        NOT NULL,
    url              text        NULL,
    closed           boolean     NOT NULL DEFAULT false,
    fixed_in_version text        NULL,
    last_synced_at   timestamptz NOT NULL,
    PRIMARY KEY (fingerprint, sink_id, destination)
);
CREATE INDEX issue_ref_sync_idx ON issue_ref (last_synced_at) WHERE NOT closed;

CREATE TABLE issue_hold (
    hold_id        uuid        PRIMARY KEY,
    fingerprint    text        NOT NULL,
    reason         text        NOT NULL CHECK (reason IN ('consent_ask', 'residual_scan', 'no_sink', 'rate_cap', 'sink_failed')),
    rendered_title text        NOT NULL,
    rendered_body  text        NOT NULL,
    created_at     timestamptz NOT NULL,
    expires_at     timestamptz NOT NULL CHECK (expires_at > created_at),
    decided_by     text        NULL CHECK (decided_by IS NULL OR decided_by ~ '^(agent|user|service|system):[^:/[:space:]]+$'),
    decision       text        NULL CHECK (decision IN ('approved', 'rejected', 'expired')),
    CHECK ((decision IS NULL) = (decided_by IS NULL) OR decision = 'expired')
);
CREATE INDEX issue_hold_pending_idx ON issue_hold (created_at) WHERE decision IS NULL;

CREATE TABLE issue_consent (
    scope_kind  text        NOT NULL,
    scope_id    text        NOT NULL,
    signal_kind text        NOT NULL,
    sink_id     text        NOT NULL,
    mode        text        NOT NULL CHECK (mode IN ('off', 'ask', 'auto')),
    set_by      text        NOT NULL CHECK (set_by ~ '^(agent|user|service|system):[^:/[:space:]]+$'),
    set_at      timestamptz NOT NULL,
    PRIMARY KEY (scope_kind, scope_id, signal_kind, sink_id)
);

CREATE TABLE issue_rate_window (
    bucket       text        NOT NULL,
    window_start timestamptz NOT NULL,
    count        integer     NOT NULL CHECK (count >= 0),
    PRIMARY KEY (bucket, window_start)
);
