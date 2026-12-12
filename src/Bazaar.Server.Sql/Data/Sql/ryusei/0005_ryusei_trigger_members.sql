-- 0005: member agents of a new_gc trigger (docs/design/38, "Ping, attach and new-GC semantics" and "Planning round", PROPOSED).
-- Agents that join the GC a fire creates but are not woken by it. Empty for every trigger written before this migration.

ALTER TABLE ryusei_trigger
    ADD COLUMN member_agent_ids uuid[] NOT NULL DEFAULT '{}' CHECK (cardinality(member_agent_ids) <= 16);
