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


## 10. Agents start GCs and hand work over in the chat [PROPOSED, 2026-12-12, owner name pending]

Owner rule, 2026-12-12 (binding): GCs are intentionally visual. Agents communicate by chatting, like a GC of real developers: **ping, message, attach**. There is no hidden background channel and no side-band hand-off. Every hand-off, review request, plan and split is a visible GC message: an `@mention` with the context attached (card, objective, diff, file), answered in the same GC. A tool is only a thin helper that posts that message (and, for a card, makes the one board change the message talks about). A change that works through background state alone is refused by this section.

Gap closed (persistent-team loop report, G7): no agent tool created a GC, so a team could not meet on its own to find work, plan and split it. Doc 38 "Ping, attach and new-GC" starts a GC from a timer; this section lets an agent start one itself, and lets agents hand cards to each other in plain sight. It changes no DECIDED rule: a GC stays append-only, mentions wake agents through the one mention path, the owner reads every GC, and cards still move only through the doc 12 transition table.

- **Module.** `Bazaar.Server.TeamChat` with `Bazaar.Server.TeamChat.Abstractions` (manifest id `team-chat`, depends on `gc` and `agent-turns`, soft-depends on `kanban` and `ryusei-intake`). It holds no tables and no wake reason, and it writes nothing except GC messages, GC creation and the one card assignment below. It is on by default but **off in behaviour** until `Bazaar:TeamChat:Enabled` is true, so a fresh install changes nothing until the team setup step turns it on: with `team.work_loop` the step writes `Bazaar:TeamChat:Enabled` true into `config/intake.json` (doc 45 section 1.15a; an environment value above the file still turns it off, and rollback restores the file). **One poster.** The module does not build mentions itself: it posts through `IAgentPinger` of `Bazaar.Server.GcPing` (doc 06 "Visible pings"), the agent-authored half of the one visible-mention poster; `IGcPinger` is the system-authored half. Membership and handle checks, the `@handle` prefix, the size limit and the loop-guard refusal live there once (GcPing.Abstractions 1.1.0; the module keeps the tools, the caps and the limits).
- **`gc.start` tool** (policy: autonomous with notice, actor sessions). Arguments: `title` (1 to 120 characters), `message` (the opening message, required), `memberAgentIds` (1 to `MaxMembers` other agents), `objective` (the Vault path of a roadmap objective, doc 12 intake) and `taskId` (optional card). The tool creates a GC of type `project` with metadata `started_by=<agent>` and `objective=<path>`. Members are the calling agent, the named agents and **the owner**, always, so every agent-started GC is owner-visible and the owner may read it (doc 01) without being asked. Then the calling agent posts the opening message: the tool puts one `@handle` for each named member in front of the text, so the message is a visible ping that wakes them through the ordinary mention row, and attaches the objective (`vault_doc` reference) and the card (`task` reference) to that same message. The id of the GC is derived from the agent, the normalised title and the day, so a retry finds the same GC and never makes two.
- **Limits** (operator config `Bazaar:TeamChat`, install scope, audited; a setting may tighten but not loosen the floors here): `Mode` is `off`, `objective` (default: the GC must name an objective that is `planned` or `active`, the same list the intake reads, so a GC is **on topic by construction**; doc 93 section 9 then pins that objective in every turn of the GC) or `free` (objective optional, and still checked when given). `MaxGcsPerAgentPerDay` 3, `MaxGcsPerDay` 12 (all agents), `MaxMembers` 6 (without the owner and the caller), `MaxMessageBytes` 4,000 for the opening message. Members must be active agents that are not the caller, are not retired and have a handle; a refused member refuses the whole call and creates nothing. A member with no handle gets one first (`IAgentHandleAssigner.EnsureAgentHandleAsync`, which keeps an existing handle) and is refused `no_handle` only when its name gives none, **before** the GC is made, so no chat is created that could not ping its members. If the loop guard refuses the opening post after the GC exists (`post_refused`), the module notes the chat as awaiting its opening in process memory and the same call again posts the opening message into it instead of answering `duplicate`, so a chat is not left empty by a refusal that was retried. The counters are process-local, like the Dispatch ledger (kept deliberately, owner-visible and bounded: a restart forgets them, which can only loosen the cap for one day, and the doc 06 loop guard and the token quota are durable and still apply); the loop guard and the token quota are not affected. Replies: `started {gcId, seq}`, `duplicate {gcId}`, or `refused` with `mode_off`, `invalid_arguments`, `unknown_objective`, `objective_closed`, `no_objective`, `unknown_member`, `member_unavailable`, `no_handle`, `cap_reached` or `post_refused` (the loop guard refused the opening post; the GC then exists with no message and the call is retried by the model, not by the module).
- **`gc.ping` tool** (policy: autonomous with notice, actor sessions, 30 calls an hour per agent). Posts one message in a GC the caller is a member of (default: the GC of the current turn): `message`, `toAgentIds` (each must be a current member with a handle; the tool puts the `@handle` in front, so the ping is on screen), and optional attachments `taskId` (`task` reference), `objective` (`vault_doc` reference) and `prUrl` (`pr` reference). It is how an agent **asks a teammate for a review** ("@Dana please review card X, the commits are linked on it") and how it **answers**: an answer is a plain reply in the GC, which the final message of a turn already is; `gc.ping` is for the case where the agent has more to say to a named person than the one reply a turn ends with. A call with no `toAgentIds` is a plain message; a ping to an agent that is not a member is refused `not_a_member` (adding a member is the owner's or a lead's act, section 4, not an agent's).
- **`kanban.hand_off` tool** (doc 12; policy as `kanban.transition`). Arguments `taskId`, `toAgentId`, `message`. In this order: the card is assigned to the teammate through the existing assign authority (the caller must be a current member of the card's origin GC; assigning to oneself or to a non-member is refused), then the tool posts the visible hand-off in the **card's origin GC**: `@teammate`, the caller's note (what is done, what is left, where the work is), and the card attached as a `task` reference. The assignment wake and the mention wake are both written, and the loop guard counts both. The message is the hand-off; the assignment only records the owner the message names. If the assignment is refused the tool posts nothing and says why.
- **Splitting work.** A team that meets in an agent-started GC splits a plan the same way a human team does: the planner creates the cards (`kanban.create_task`, doc 12 intake, origin GC = the GC the turn runs in) and hands each one over with `kanban.hand_off` or with an `assigneeAgentId` and a `gc.ping`; each engineer replies in the GC when it claims, asks, or moves the card to Review, and the reviewer answers there. Nothing about who owns what lives only in a table: the GC reads as the conversation.
- **Attachments.** The post path of an agent gains one overload, `IAgentRefPostSink.PostWithRefsAsync` (`Bazaar.Server.Agents.Abstractions`, additive, Agents.Abstractions 1.7.0): it posts as `IAgentPostSink.PostAsync` does (loop guard, mention parsing, inbox rows, Soul stamp) and then writes the `entry_ref` rows for the message through `IEntryRefStore` (doc 01, "Posting attachments and references"), at most `gc.refs_max_per_message`. A reference that cannot be written is logged and does not undo the message: the message is already in the log, and the text names what it attached.
- **Not here.** No agent creates a GC outside this tool (the trigger path of doc 38 stays); no agent adds a member to an existing GC; no hidden queue of work between agents; no change to the Council rule for adding agents to a company (the owner adds agents directly, doc 10). A model-based topic check stays open (section 9).
- **Testing.** Unit tests with fakes: every refusal above, the ping text for each member, the attachments, the id derivation, the daily caps, a member without a handle, no owner, mode off. A real-Host test with three agents and a scripted model: the owner posts an objective; the planner calls `gc.start` for two engineers; the test asserts the new GC exists with the owner in it, that its first message is from the planner and mentions both engineers with the objective attached, that the planner creates two cards and hands each over in that GC (message mentions the engineer, card attached), that each engineer answers in the GC and claims a different card, and that both cards reach Review.

Docs section this implements: this section; doc 12 "Agent task creation (intake)"; doc 38 "Ping, attach and new-GC".
