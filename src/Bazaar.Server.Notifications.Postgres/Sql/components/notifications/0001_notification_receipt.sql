-- 0001 (component notifications): delivery receipts of the channel registry (doc 94). One row per (channel, idempotency key).
-- 'in_flight' marks a send in progress and is deleted on failure; 'done' keeps the receipt so a repeated key sends nothing.
-- A row left in_flight by a crashed process is taken over after the store's stale window. No foreign keys.

CREATE TABLE notification_receipt (
    channel            text        NOT NULL,
    key                text        NOT NULL,
    state              text        NOT NULL CHECK (state IN ('in_flight', 'done')),
    channel_message_id text,
    already_sent       boolean     NOT NULL DEFAULT false,
    reserved_at        timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (channel, key),
    CHECK (state <> 'done' OR channel_message_id IS NOT NULL)
);

GRANT SELECT, INSERT, UPDATE, DELETE ON notification_receipt TO bazaar_app;
