-- Dev chat seed for scripts/dev/up.sh. Idempotent: re-running adds nothing new.
-- Variables (psql -v): owner_id, agent_id, gc_id. They are fixed local dev ids, not secrets.
-- gc_member is insert-only (joined_seq is part of its key), so membership is added only when no active row exists.
INSERT INTO gc (gc_id, type_key, title, created_by)
VALUES (:'gc_id', 'general', 'Dev chat', :'owner_id')
ON CONFLICT (gc_id) DO NOTHING;

-- The dev agent's own row: inbox rows are written only for principals that have an agent row (a human has none).
INSERT INTO agent (agent_id, name, state)
VALUES (:'agent_id', 'Charles', 'active')
ON CONFLICT (agent_id) DO NOTHING;

-- Free-text role and model labels (doc 06, doc 24 Org directory): the GC reads them for the role and model badges on the agent's
-- messages. Only filled when empty, so an operator's edit is kept.
UPDATE agent SET role = COALESCE(role, 'engineer'), model = COALESCE(model, 'Sonnet 5.5')
WHERE agent_id = :'agent_id' AND (role IS NULL OR model IS NULL);

INSERT INTO gc_member (gc_id, principal_id, role, joined_seq)
SELECT :'gc_id', m.principal_id, 'member', 0
FROM (VALUES (:'owner_id'::uuid), (:'agent_id'::uuid)) AS m(principal_id)
WHERE NOT EXISTS (
    SELECT 1 FROM gc_member existing
    WHERE existing.gc_id = :'gc_id' AND existing.principal_id = m.principal_id AND existing.left_seq IS NULL
);

-- Charles may use the FreeLLMAPI route and nothing else (deny by default). Inserted once; later edits go through the policy store.
INSERT INTO agent_model_policy (agent_id, allowed, default_route, version, changed_by, changed_at)
VALUES (:'agent_id', '["agent-default"]'::jsonb, 'agent-default', 1, 'dev-seed', now())
ON CONFLICT (agent_id) DO NOTHING;

-- The dev agent's Soul: an agent with no Soul binding cannot post (the post sink refuses an unstamped post, doc 06). One
-- dev-only version 1 with placeholder hashes, bound once. Not a real Soul; it carries no personal data.
INSERT INTO soul_versions (soul_id, version, charter_sha256, preferences, content_sha256, author, reason)
VALUES ('00000000-0000-7000-8000-000000000010', 1, repeat('0', 64), '{}', repeat('1', 64), 'dev-seed', 'Dev chat agent')
ON CONFLICT DO NOTHING;

INSERT INTO soul_agent_binding (agent_id, soul_id, event, reason)
SELECT :'agent_id', '00000000-0000-7000-8000-000000000010', 'bound', 'Dev chat agent'
WHERE NOT EXISTS (SELECT 1 FROM soul_agent_binding WHERE agent_id = :'agent_id');

-- Always on shift: the default schedule is Monday to Friday 09:00-17:00 UTC with a night curfew, which would keep a dev agent
-- off shift (and unwoken) most of the time. Doc 09; the schedule row is created at first start, so this updates or inserts it.
INSERT INTO agent_schedule (agent_id, tz, shifts, curfew)
VALUES (:'agent_id', 'UTC', '[{"start":"00:00","end":"23:59","days":"Mon,Tue,Wed,Thu,Fri,Sat,Sun"}]', NULL)
ON CONFLICT (agent_id) DO UPDATE
SET shifts = EXCLUDED.shifts, curfew = NULL, version = agent_schedule.version + 1, updated_at = now();
