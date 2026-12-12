-- Consumed marker of memory consolidation (docs/design/08-memory-system.md section 7.1). One row per agent: the greatest episode note id
-- (a ULID, so id order is time order) a completed consolidation run has consumed. The Vault holds the episodes; this row only says where the
-- next run starts, and is derived state: losing it makes the next run re-read old episodes, never lose one. Namespace constellation.
CREATE TABLE constellation_memory_consolidation_cursor (
    agent_id        text        PRIMARY KEY CHECK (agent_id <> ''),
    last_episode_id text        NOT NULL CHECK (last_episode_id <> ''),
    updated_at      timestamptz NOT NULL DEFAULT now()
);

GRANT SELECT, INSERT, UPDATE ON constellation_memory_consolidation_cursor TO bazaar_app;
