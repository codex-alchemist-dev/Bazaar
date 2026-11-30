-- Delivery bookkeeping for hand-overs (docs/design/15-security-taint-and-approvals.md, "Hand-over rows and delivery"): the first time an
-- accepted row reached its actor. A row delivers to the agent whose reader session produced it.
ALTER TABLE handover ADD COLUMN IF NOT EXISTS delivered_at timestamptz NULL;

CREATE INDEX IF NOT EXISTS handover_pending_idx ON handover (agent_id, created_at) WHERE status = 'accepted' AND delivered_at IS NULL;
