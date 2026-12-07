-- Rebuild queue lease, reclaim and backoff (docs/design/37-distribution-matrix-and-packaging.md section 4a; PROPOSED, weekly audit 2026-12-07 W4).
-- A claim takes a lease the runner renews; a running row whose lease expired is reclaimed by the next claim, so a host that died mid-rebuild
-- never blocks every later rebuild through module_rebuild_one_active. not_before and release_count back off a job put back for an owner approval.
ALTER TABLE module_rebuild
    ADD COLUMN lease_owner      text,
    ADD COLUMN lease_expires_at timestamptz,
    ADD COLUMN heartbeat_at     timestamptz,
    ADD COLUMN not_before       timestamptz,
    ADD COLUMN release_count    integer NOT NULL DEFAULT 0;
