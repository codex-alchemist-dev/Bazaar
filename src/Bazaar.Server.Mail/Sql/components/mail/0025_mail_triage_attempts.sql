-- Retry bookkeeping for inbound mail left held by a crash or a failed reader step (docs/design/22-email-subsystem.md, "Mailbox-to-agent map
-- and the held-mail sweeper", PROPOSED). The sweeper counts every attempt before it runs the reader, so a crash mid-attempt counts too.
-- Additive: both columns have defaults, so existing rows and the delivery writer are unchanged.

ALTER TABLE mail_message
    ADD COLUMN triage_attempts        integer     NOT NULL DEFAULT 0 CHECK (triage_attempts >= 0),
    ADD COLUMN triage_last_attempt_at timestamptz NULL;

-- Only held inbound rows are ever scanned by the sweeper.
CREATE INDEX mail_message_held_idx ON mail_message (created_at) WHERE direction = 'inbound' AND state = 'held';
