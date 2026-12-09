-- Quota ledger for sandbox branches (docs/design/26-fun-systems.md section 3, "What If sandbox flow"; PROPOSED). One row per granted branch
-- start. A refund sets refunded_at once (idempotent per grant); the quota counts grants of the last 24 hours that are not refunded.

CREATE TABLE what_if_quota_grant (
    grant_id    uuid        PRIMARY KEY,
    run_id      uuid        NOT NULL,
    branch      text        NOT NULL CHECK (length(branch) BETWEEN 1 AND 64),
    granted_at  timestamptz NOT NULL,
    refunded_at timestamptz
);

CREATE INDEX what_if_quota_grant_granted_idx ON what_if_quota_grant (granted_at) WHERE refunded_at IS NULL;
