-- archived_at guard (doc 01 "Attachments, embeds, archiving", PROPOSED; audit 2026-11-30). bazaar_app holds UPDATE on gc (archived_at),
-- so a plain UPDATE could clear the archive stamp and make an archived GC writable again with no event in the log. This trigger makes
-- clearing legal only inside the unarchive path: GcLogWriter sets the transaction-local setting bazaar.allow_unarchive to 'on' in the
-- same transaction as the unarchive system event, runs the UPDATE, and sets it back to 'off'. Fail closed: a missing or any other
-- value of the setting refuses. Moving a non-null archived_at to another non-null value is refused always (the stamp is the time of
-- the archive event). Setting a NULL stamp (an archive) is not touched. Own namespace, because common/ is frozen.
-- A role that can SET the setting itself can clear the stamp; the table owner and superusers are outside this guard by design (the guard
-- stops application-level mistakes and the bazaar_app role, not a database administrator).
CREATE OR REPLACE FUNCTION gc_archived_at_guard() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.archived_at IS NOT NULL AND NEW.archived_at IS DISTINCT FROM OLD.archived_at THEN
        IF NEW.archived_at IS NOT NULL THEN
            RAISE EXCEPTION 'gc.archived_at cannot change from one value to another (gc %)', OLD.gc_id
                USING ERRCODE = 'check_violation';
        END IF;
        IF COALESCE(current_setting('bazaar.allow_unarchive', true), 'off') IS DISTINCT FROM 'on' THEN
            RAISE EXCEPTION 'gc.archived_at can be cleared only by the unarchive path (gc %)', OLD.gc_id
                USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS gc_archived_at_guard ON gc;
CREATE TRIGGER gc_archived_at_guard BEFORE UPDATE OF archived_at ON gc
    FOR EACH ROW EXECUTE FUNCTION gc_archived_at_guard();
