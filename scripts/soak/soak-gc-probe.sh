#!/usr/bin/env bash
# GC visibility probe for the work-loop soak (owner rule 2026-12-12: hand-offs are visible chat messages, not side channels).
# Read-only against the soak's managed Postgres. Message bodies are sealed, so it counts events per GC and author, not text.
# Docs section this implements: docs/design/34 "Work-loop soak" (PROPOSED), runbook docs/runbooks/soak-loop.md.
#   scripts/soak/soak-gc-probe.sh [--port 54320] [--user bazaar_admin]
set -uo pipefail
PORT=54320; USER_=bazaar_admin
while [ $# -gt 0 ]; do case "$1" in --port) PORT="$2"; shift 2;; --user) USER_="$2"; shift 2;; *) echo "unknown option: $1" >&2; exit 64;; esac; done
q() { psql -h 127.0.0.1 -p "$PORT" -U "$USER_" postgres -At -F ' | ' -c "$1"; }
echo "## Messages by GC kind and author (gc_event kind=message)"
q "select g.type_key, e.author_kind, coalesce(a.name,'-') as author, count(*) from gc_event e join gc g using(gc_id) left join agent a on a.agent_id=e.author_id and e.author_kind='agent' where e.kind='message' group by 1,2,3 order by 1,4 desc"
echo "## Cards created, by state, with a message from the owner agent in the card's origin GC (visible hand-off)"
q "select t.state, count(*) as cards, count(*) filter (where exists (select 1 from gc_event e where e.gc_id=t.origin_gc_id and e.kind='message' and e.author_id=t.owner_agent_id)) as owner_posted_in_origin_gc, count(*) filter (where t.origin_gc_id is null) as no_origin_gc from tasks t group by 1 order by 1"
echo "## Loop guard trips and whether a system message follows in the same GC (notice visible)"
q "select g.kind, count(*) as trips, count(*) filter (where g.gc_id is null) as no_gc, count(*) filter (where g.gc_id is not null and exists (select 1 from gc_event e where e.gc_id=g.gc_id and e.author_kind='system' and e.kind='message' and e.created_at>=g.created_at)) as notice_after from guard_event g group by 1"
echo "## Duplicate agent posts: same author, same GC, same second (Thinking GCs excluded: one line per model step)"
q "select count(*) from (select e0.gc_id, e0.author_id, date_trunc('second', e0.created_at) s, count(*) c from gc_event e0 join gc g0 using(gc_id) where e0.kind='message' and e0.author_kind='agent' and g0.type_key<>'thinking' group by 1,2,3 having count(*)>1) d"
echo "## Agent mentions: inbox mention items still pending after 10 minutes (unanswered pings)"
q "select a.name, i.kind, count(*) from inbox_item i join agent a using(agent_id) where i.state='pending' and i.created_at < now()-interval '10 minutes' group by 1,2 order by 3 desc"
