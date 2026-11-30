-- 0005 (gc namespace): an approved DM or Thinking GC access request can be revoked (doc 01, DM owner-read flow, PROPOSED).
-- A revoked row stays for the record and grants nothing: the read rule only counts rows whose status is 'approved'.

ALTER TABLE gc_access_request DROP CONSTRAINT gc_access_request_status_check;
ALTER TABLE gc_access_request
    ADD CONSTRAINT gc_access_request_status_check CHECK (status IN ('pending', 'approved', 'denied', 'withdrawn', 'revoked'));

ALTER TABLE gc_access_request
    ADD COLUMN revoked_by uuid,
    ADD COLUMN revoked_at timestamptz,
    ADD CONSTRAINT gc_access_request_revoked_check CHECK ((status = 'revoked') = (revoked_by IS NOT NULL AND revoked_at IS NOT NULL));

GRANT UPDATE (revoked_by, revoked_at) ON gc_access_request TO bazaar_app;
