-- Doc 56 section 9 (PROPOSED) and doc 48 section 5.5a: the module keeps no hash chain. Each merge audit row stores a SHA-256 digest of
-- its own fields, and the same transaction appends a Tabula audit entry (kind offline_sync.merge) that carries the digest, so the chain
-- vouches for the row. Rows written before this migration have no digest.
ALTER TABLE offline_merge_audit ADD COLUMN IF NOT EXISTS audit_digest text;
