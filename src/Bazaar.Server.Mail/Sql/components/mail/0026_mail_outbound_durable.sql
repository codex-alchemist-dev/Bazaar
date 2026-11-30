-- Durable outbound store (docs/design/22-email-subsystem.md, "Durable outbound store and the Sent copy", PROPOSED). Additive: the data a retry
-- needs to rebuild a send is sealed through the column sealer (table mail_outbound, column payload, row key the idempotency key, scope mail),
-- like a message body. The lease marks a send in progress so a crashed process's row can be claimed again. last_error is a short fixed reason
-- code, never exception text or content.

ALTER TABLE mail_outbound
    ADD COLUMN payload_key_id      uuid        NULL,
    ADD COLUMN payload_ct          bytea       NULL,
    ADD COLUMN payload_nonce       bytea       NULL,
    ADD COLUMN lease_until         timestamptz NULL,
    ADD COLUMN last_error          text        NULL CHECK (last_error IS NULL OR char_length(last_error) <= 64),
    ADD COLUMN backend_message_id  text        NULL,
    ADD COLUMN created_at          timestamptz NOT NULL DEFAULT now(),
    ADD CONSTRAINT mail_outbound_payload_triplet CHECK ((payload_ct IS NULL) = (payload_key_id IS NULL) AND (payload_ct IS NULL) = (payload_nonce IS NULL));

CREATE INDEX mail_outbound_due_idx ON mail_outbound (status, next_attempt_at);
