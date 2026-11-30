-- Org cycle refusal gets a constraint name (docs/design/24 section 2). common/0018 raised the reports_to cycle with SQLSTATE
-- check_violation and no name, the same code as the CHECK constraints, so the writer could not tell a cycle from a bad span.
-- This file replaces the trigger function only. The table, the trigger and every rule stay as 0018 wrote them; the only change
-- is CONSTRAINT = 'org_relation_no_cycle' on the cycle raise, which sets the error's constraint name. The file lives in the org
-- namespace because common is frozen; it runs after common, so the function it replaces exists.

CREATE OR REPLACE FUNCTION org_relation_write_check() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    closes_cycle boolean;
BEGIN
    IF TG_OP = 'UPDATE' THEN
        IF OLD.ends_at IS NOT NULL THEN
            RAISE EXCEPTION 'org_relation % has ended and is read-only', OLD.id USING ERRCODE = 'check_violation';
        END IF;
        IF (NEW.id, NEW.kind, NEW.from_agent_id, NEW.to_agent_id, NEW.project_id, NEW.starts_at, NEW.created_by)
           IS DISTINCT FROM (OLD.id, OLD.kind, OLD.from_agent_id, OLD.to_agent_id, OLD.project_id, OLD.starts_at, OLD.created_by) THEN
            RAISE EXCEPTION 'org_relation % identity fields are fixed after insert', OLD.id USING ERRCODE = 'check_violation';
        END IF;
        RETURN NEW;
    END IF;

    IF NEW.kind = 'reports_to' AND NEW.ends_at IS NULL THEN
        PERFORM pg_advisory_xact_lock(hashtextextended('org.reports_to:' || coalesce(NEW.project_id::text, 'company'), 0));
        -- Walk up from the new manager through live reports_to edges of the same scope. UNION (not UNION ALL) stops on
        -- any loop that already exists in the data.
        WITH RECURSIVE up(agent_id) AS (
            SELECT NEW.to_agent_id
            UNION
            SELECT r.to_agent_id
            FROM up
            JOIN org_relation r ON r.from_agent_id = up.agent_id
            WHERE r.kind = 'reports_to' AND r.ends_at IS NULL AND r.project_id IS NOT DISTINCT FROM NEW.project_id
        )
        SELECT EXISTS (SELECT 1 FROM up WHERE up.agent_id = NEW.from_agent_id) INTO closes_cycle;
        IF closes_cycle THEN
            RAISE EXCEPTION 'org.reports_to cycle: % would report to % through its own chain', NEW.from_agent_id, NEW.to_agent_id
                USING ERRCODE = 'check_violation', CONSTRAINT = 'org_relation_no_cycle';
        END IF;
    END IF;
    RETURN NEW;
END
$$;
