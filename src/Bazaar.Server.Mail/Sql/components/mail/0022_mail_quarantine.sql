-- Inbound quarantine metadata (docs/design/22-email-subsystem.md, "Quarantine and reporting"; work package 5).
-- Metadata only: reason codes, sender domain, auth summary, time and state. No subject, body or link is stored here; raw
-- content stays out of agent context (doc 22 inbound step 7). The mailbox is held as its address parts, so a held message
-- needs no mail_mailbox row (a message for an unknown address is held too).
-- The reason codes are the QuarantineReason names, e.g. 'ScamSuspected'. Quarantine is always on; no setting reaches this table.

CREATE TABLE mail_quarantine (
    id              uuid        PRIMARY KEY,
    domain          text        NOT NULL CHECK (domain = lower(domain) AND domain <> ''),
    local_part      text        NOT NULL CHECK (local_part <> ''),
    backend_id      text        NOT NULL,
    rfc_message_id  text        NULL,
    sender_domain   text        NULL CHECK (sender_domain IS NULL OR sender_domain = lower(sender_domain)),
    reason_codes    text[]      NOT NULL CHECK (cardinality(reason_codes) >= 1),
    auth_result     text        NOT NULL,
    state           text        NOT NULL DEFAULT 'held' CHECK (state IN ('held', 'released', 'purged', 'reported')),
    received_at     timestamptz NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now()
);

-- Duplicate delivery is normal: one held entry per message id in a mailbox (doc 22 behaviour).
CREATE UNIQUE INDEX mail_quarantine_rfc_id_idx ON mail_quarantine (domain, local_part, rfc_message_id)
    WHERE rfc_message_id IS NOT NULL;

CREATE INDEX mail_quarantine_state_idx ON mail_quarantine (state, received_at DESC);
