-- 0007 (gc namespace): one pending DM access request per (gc, requester) (docs/design/01 "DM owner-read flow").
--
-- RequestAsync checks for a pending row before it inserts, which two simultaneous requests can both pass. This index makes the
-- database refuse the second one; the store then returns the first. The index is only created when no pair is pending twice
-- already, because a build must not fail to start over old rows: an install with such rows keeps the check-then-insert guard
-- until the duplicates are resolved by hand and this migration's statement is run again.
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM gc_access_request WHERE status = 'pending' GROUP BY gc_id, requester HAVING count(*) > 1) THEN
        CREATE UNIQUE INDEX IF NOT EXISTS gc_access_request_one_pending
            ON gc_access_request (gc_id, requester) WHERE status = 'pending';
    ELSE
        RAISE NOTICE 'gc_access_request has duplicate pending requests; the one-pending index was not created.';
    END IF;
END $$;
