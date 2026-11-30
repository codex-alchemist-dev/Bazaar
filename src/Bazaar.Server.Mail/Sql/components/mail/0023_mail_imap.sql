-- IMAP read side of the built-in mail server (docs/design/22-email-subsystem.md, "Built-in SMTP/IMAP server module (WP9)"). Additive only:
-- per-mailbox UIDVALIDITY and UIDNEXT, and per-message UID, system flags and an expunge mark. A message is never deleted by IMAP:
-- EXPUNGE sets imap_expunged_at, so the GC history and the audit trail keep it (doc 22: GCs are append-only).
-- UIDs come from a counter on the mailbox row, taken by a BEFORE INSERT trigger, so any writer (the inbound pipeline, the outbound
-- path) gets the next UID in arrival order and a UID is never reused. Flags are a bit mask: 1 Seen, 2 Answered, 4 Flagged,
-- 8 Deleted, 16 Draft.

ALTER TABLE mail_mailbox
    ADD COLUMN imap_uidvalidity bigint NOT NULL DEFAULT (1 + (extract(epoch FROM clock_timestamp())::bigint % 4294967294))
        CHECK (imap_uidvalidity BETWEEN 1 AND 4294967295),
    ADD COLUMN imap_uidnext bigint NOT NULL DEFAULT 1
        CHECK (imap_uidnext BETWEEN 1 AND 4294967295);

ALTER TABLE mail_message
    ADD COLUMN imap_uid bigint NULL CHECK (imap_uid IS NULL OR imap_uid BETWEEN 1 AND 4294967294),
    ADD COLUMN imap_flags smallint NOT NULL DEFAULT 0 CHECK (imap_flags BETWEEN 0 AND 31),
    ADD COLUMN imap_expunged_at timestamptz NULL;

-- Rows that exist before this migration get UIDs in creation order.
WITH numbered AS (
    SELECT id, row_number() OVER (PARTITION BY mailbox_id ORDER BY created_at, id) AS n
    FROM mail_message
)
UPDATE mail_message m SET imap_uid = numbered.n FROM numbered WHERE m.id = numbered.id;

UPDATE mail_mailbox mb
SET imap_uidnext = COALESCE((SELECT max(m.imap_uid) FROM mail_message m WHERE m.mailbox_id = mb.id), 0) + 1;

CREATE UNIQUE INDEX mail_message_imap_uid_idx ON mail_message (mailbox_id, imap_uid) WHERE imap_uid IS NOT NULL;

CREATE FUNCTION mail_message_assign_imap_uid() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.imap_uid IS NULL THEN
        UPDATE mail_mailbox SET imap_uidnext = imap_uidnext + 1 WHERE id = NEW.mailbox_id
        RETURNING imap_uidnext - 1 INTO NEW.imap_uid;
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER mail_message_imap_uid BEFORE INSERT ON mail_message
    FOR EACH ROW EXECUTE FUNCTION mail_message_assign_imap_uid();
