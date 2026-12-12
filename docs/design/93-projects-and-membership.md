# 93 Projects and membership

Status: PROPOSED (2026-11-22). Nothing here is DECIDED. Docs first: the code PR follows this one.
Depends on: `04-postgres-schema-and-migrations.md`, `12-kanban-and-dependencies.md`, `24-company-systems-core.md` section 2 (Org chart, loans), `08-memory-system.md` (project areas), `18-vault.md`, `38-ryusei-fuda.md`.

## 1. Why this doc exists

Several designs say "the project's members" and none defines the project or its members. `tasks.project_id`, `calendar.project_id` and `org_relation.project_id` are bare uuids, and their SQL comments say the project table arrives later. Doc 12 limits board reads to the owner because "no table links people or agents to a project". Doc 08 and doc 18 (project areas, `projects/<slug>/**`, `twin/<slug>/**`) key read access on `IProjectMembership`, which has no production source, so an agent reads no project area on a live server. This doc defines that source and nothing else.

## 2. Scope

In scope: the `project` table, the member link, how loans count, the `IProjectMembership` source, and its change audit. Out of scope: boards, tasks, schedules, the Org view and anything Kanban or RyuseiFuda own. Those keep their own tables and only gain a foreign key to `project`.

## 3. Model [PROPOSED]

```sql
project (id uuid PK, slug text UNIQUE NOT NULL CHECK (slug ~ '^[a-z0-9][a-z0-9-]{0,62}$'),
         title text NOT NULL, state text CHECK (state IN ('active','archived')),
         created_by, created_at, version bigint)
project_member (project_id, principal_kind text CHECK (principal_kind IN ('agent','user')),
                principal_id uuid, role text CHECK (role IN ('lead','member')),
                starts_at, ends_at NULL, added_by, version bigint,
                PRIMARY KEY (project_id, principal_kind, principal_id))
```

- The slug is immutable once set. It is the path segment in the Vault, so a rename is a move plus a new project, not an edit.
- `project_id` columns elsewhere may gain a foreign key to `project(id)` in the module that owns each table, in its own change. This doc does not force it.
- Titles are free text and follow the encrypted-personal-fields rule of doc 04 where they hold personal data.

## 4. Who counts as a member [PROPOSED]

- **Agents:** a row in `project_member` that is current (`starts_at <= now`, `ends_at` null or later), **or** a current `org_relation` row of kind `lent_to` whose `project_id` matches and whose `to_agent_id` is the agent. Doc 24 already says a loan adds the agent to the project's member list with an end date; this section states the read path. A loan row is not copied into `project_member`; the membership source unions the two, so a loan that ends stops granting access with no cleanup job. Recommended answer to the open choice "do loans count": yes, as above.
- **Humans:** only through `project_member` rows. The owner reads every project without a row (doc 12, doc 18).
- **`reports_to` edges grant nothing** (doc 24, "No authority").
- **Archived projects:** members keep read access, nobody gains write access. Archiving never deletes rows.
- **Fail closed:** an unknown principal, an unknown project, a malformed slug or a database error yields no membership, never all.

## 5. Interface [PROPOSED]

`IProjectMembership.ProjectsOf(VaultPrincipal)` (already in `Bazaar.Server/Memory/Access`) returns the immutable slug set. The production implementation lives in a module (`Bazaar.Server.Projects` with `.Abstractions`), not in `Bazaar.Server`. It reads `project`, `project_member` and `org_relation` in one query and caches nothing beyond a request (doc 48: changes take effect at the next request). The module also owns the write API (`create`, `add_member`, `end_membership`, `archive`), each audited with actor, diff and time (doc 48), and `project.*` settings.

## 6. Settings [PROPOSED]

| Setting | Default | Notes |
|---|---|---|
| `projects.creators` | `owner` | Who may create a project; widening is audited. |
| `projects.member_adders` | `lead_and_owner` | Who may add members. Adding an agent follows the Council rule of doc 10 where that doc requires a vote. |
| `projects.loans_grant_read` | `true` | Recommended answer: true. A false value restricts project areas to `project_member` rows only. May tighten, never loosen below the owner-only floor. |

## 7. Open questions

1. Does adding an agent to a project need a Council vote (doc 10, membership motions) or only the lead? Recommended: lead adds, Council only when the project's `projects.member_adders` is set to `council`.
2. Should project GCs be created with the project and their membership follow `project_member`? Recommended: yes, through `IGcProvisioner`, as a follow-up.
3. Kanban board reads (doc 12) widening to project members is a separate owner decision that this doc enables but does not make.

## 8. Follow-up: membership-scoped client project list [PROPOSED]

Clients need a project id for the Kanban board and the Schedule pane, and the desktop heads have no project picker. The membership source above also needs a route that lists a person's projects. [PROPOSED] A membership-scoped client route (for example `POST company/projects`) returns only the projects the caller may see under section 4: rows of `project` joined to a current `project_member` row for the caller's principal, plus current `lent_to` loans of the caller's agents (`org_relation`, `ends_at` null or later). It returns `{id, name, slug}` per project and nothing about other members. The route fails closed as section 4 does, and it is the follow-up that replaces the interim source below.

Interim use [PROPOSED]: until that route exists, the desktop client project picker (`Bazaar.Client.Projects`) reads the project list from the Org directory route (`POST company/org`, field `projects`). That route lists every Kanban board for every caller, so it widens visibility beyond section 4 and is only acceptable as an interim source behind the picker's `IProjectSource` port. It must be replaced by the membership-scoped route before any client shows a project list to a person who is not the owner. This interim use is not a decision on section 4 or section 5.

## 9. Objective anchor for project GCs [PROPOSED, 2026-12-12]

Owner card, 2026-12-12 11:40Z: "on topic" in a project GC means the current project objective, the Vault objectives that `Bazaar.RyuseiFuda.Intake` already reads (doc 12, "Agent task creation (intake)"; doc 38 layer 3). Not the card in hand, and not a human-set topic line. An agent may still discuss any card that sits under an objective, because a card links to its objective.

Rules:
- **Pin.** Every turn whose trigger GC is a project GC carries one short section naming the active objectives (path and title, at most `Bazaar:ObjectiveAnchor:MaxObjectives`, default 5), in the Task state section of doc 06 "Context assembly". A project GC is one the presence lookup reads as `TurnGcKind.Project` (type key `project`, or a non-private GC with a `project` metadata slug, doc 01). The pin carries no message text and no card text. A turn in any other GC (DM, Thinking, council, vote, general) gets nothing, and neither does a turn with no trigger GC.
- **Which objectives.** Those with status `active`, as the intake reads them. With none active, `planned` ones; with none at all, no pin and no nudge. A GC whose project slug differs from the intake board is not matched in this version: the pin lists the configured intake Vault's objectives for every project GC.
- **Drift nudge.** When the last `Bazaar:ObjectiveAnchor:DriftWindow` readable messages (default 6) of the trigger GC share no significant word with any pinned objective's title or path, the pin adds one sentence telling the agent that the thread has moved off the objectives and to bring it back, or to say so once, before adding more. The test is lexical on purpose: words of four letters or more, lower-cased, a fixed stop-word list removed. It reads only what the agent's own grant lets it read (doc 01), and a read failure means no nudge. It judges only a window of at least `Bazaar:ObjectiveAnchor:DriftMinMessages` messages (default 3) holding at least `DriftMinWords` significant words (default 8), so chit-chat is not nudged. The nudge changes no limit and blocks nothing; it is words in the context. A model-based topic check is a possible later step and is not part of this section.
- **Defaults.** It is inert unless the intake is configured with a project and a Vault (it uses the same objectives), and `Bazaar:ObjectiveAnchor:Enabled` (default `true`) switches it off. `Bazaar:ObjectiveAnchor:DriftNudge` (default `true`) switches the nudge off and keeps the pin.
- **Module.** `Bazaar.RyuseiFuda.Anchor` (manifest `ryusei-anchor`, depends on `ryusei-intake`). It is a read-only context source and holds no tables.

Open: whether the pin should follow the project's own Vault once doc 93 section 7 question 2 gives GCs a project id the intake can match; whether the nudge should name the nearest objective.

