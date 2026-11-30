-- Sealed authentication results for inbound mail (docs/design/22-email-subsystem.md, "Inbound delivery, submission and mail sealing",
-- PROPOSED). The SPF, DKIM and DMARC results of a delivered message are a class A payload sealed through the column sealer with table
-- mail_message, column auth, row key the message id and scope mail (doc 63 section 9), like the body. Additive: auth_json stays and is
-- written as '{}' by the delivery module; the screen codes (the same results as words, no content) stay in screen_codes for listings.

ALTER TABLE mail_message
    ADD COLUMN auth_key_id uuid  NULL,
    ADD COLUMN auth_ct     bytea NULL,
    ADD COLUMN auth_nonce  bytea NULL,
    ADD CONSTRAINT mail_message_auth_triplet CHECK ((auth_ct IS NULL) = (auth_key_id IS NULL) AND (auth_ct IS NULL) = (auth_nonce IS NULL));
