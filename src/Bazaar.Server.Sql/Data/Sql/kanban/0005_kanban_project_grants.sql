-- Runtime grants for kanban_project (doc 12, "Owner board commands", PROPOSED). 0004 created the table without grants, so the
-- runtime role could neither list board names nor write them. The board.create command inserts and renames a row; it never deletes one.
-- Guarded like the other module migrations: a test database may have no bazaar_app role.

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'bazaar_app') THEN
        GRANT SELECT, INSERT, UPDATE ON kanban_project TO bazaar_app;
    END IF;
END
$$;
