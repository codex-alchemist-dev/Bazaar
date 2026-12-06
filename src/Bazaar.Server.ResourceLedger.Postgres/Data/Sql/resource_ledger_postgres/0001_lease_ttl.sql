-- The TTL each lease was granted with (docs/design/74-hardware-probe-and-resource-ledger.md section 6.3). A refresh extends a lease by
-- its own TTL, and a restart reconcile rewrites expires_at to the grace period, so the TTL cannot be derived from resource_lease and
-- that table (migration 0001 of resource_ledger) has no column for it. Kept in this provider's own namespace, with no foreign key into
-- another component's table; a row is written in the transaction that grants the lease.
CREATE TABLE resource_lease_ttl (
    lease_id uuid   PRIMARY KEY,
    ttl_ms   bigint NOT NULL CHECK (ttl_ms > 0)
);
