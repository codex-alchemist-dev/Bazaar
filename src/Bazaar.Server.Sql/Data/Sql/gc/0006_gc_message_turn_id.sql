-- 0006 (gc namespace): the agent turn that wrote a message (docs/design/01 "Turn link on a message", PROPOSED; docs/design/23
-- "the GC cost chip joins gw_usage on turn_id"; docs/design/02 badges).
--
-- Nullable, no backfill: messages written before this migration, and every message not written by an agent turn, stay null and
-- show no cost. No foreign key to the turn tables, because GC and the agent runtime are separate modules. Rows are not updated:
-- the column is set once at insert by the server, and gc_message stays insert-only.

ALTER TABLE gc_message ADD COLUMN IF NOT EXISTS turn_id uuid;
