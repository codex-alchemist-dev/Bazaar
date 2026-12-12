# Kanban and Dependencies

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 3 · Folded into RyuseiFuda by owner decision (2026-11-16): this board is RyuseiFuda's macro board, layer 1 (`38-ryusei-fuda.md`). Its rules are unchanged. Agent scheduling and re-invocation belong to RyuseiFuda layer 2, not this board
Depends on: `01-gc-data-model.md` (GC rows, pinned messages), `02-wire-protocol-and-sync.md` (board stream and resync), `04-postgres-schema-and-migrations.md` (conventions, NOTIFY), `06-agent-runtime.md` (agent ids, wake reasons), `09-work-life-simulation.md` (work-life scheduler), `10-council-and-voting.md` (gates), `15-security-taint-and-approvals.md` (tool dispatch, approvals, taint), `18-vault.md` (VaultWriter, Vault links), `21-github-integration.md` (PR events, merge). Used by: `23-observatory-and-usage.md` (events), `24-company-systems-core.md` (Interrupt System and Calendar consume events), `17-coding-agent-harness.md` (work-start guard), `11-reputation-and-peer-review.md` (outcomes), `27-client-architecture.md`, `28-windows-client.md`, `29-android-client.md` (board UI).

## Purpose
Kanban shows what can start, what waits on what, and who is accountable. It is a dependency manager, not a to-do list: the server refuses to start a task while a prerequisite is unfinished, so an agent cannot begin C before B is Done. Every state change has its reason in the task's GC.

## Decided inputs
- Dependency board with five columns: Backlog, Ready, In progress, Review, Done. "Blocked" is shown automatically on any card with an unfinished prerequisite; it is not a column (`CLAUDE.md`; `Bazaar.md` §4).
- GCs are the coordination system; events serve GCs, never replace them. GC history is append-only; messages may be edited, and every version is kept (`Bazaar.md` §2; DECISIONS-LOG round 1, C09).
- **Done on a PR card means the PR is merged; reviewer approval is a visible flag.** The owner merges from the Bazaar clients and the server performs the merge on signed approval (DECISIONS-LOG round 8, C28 and C25; round 12, C25).
- **Taint:** external content taints a session hard; hard taint gates only outward high-impact steps (posting, sending, spending, push or merge). A board move is not one (DECISIONS-LOG round 2, C06; round 6, C18).
- Interrupt System contract is owned by `24-company-systems-core.md` (round 9, C35). Company Calendar's `calendar_event` is owned there too (round 12, C45).
- Pub/sub: Postgres NOTIFY for fan-out; this board needs no Valkey or Garnet (round 1, C07).
- This doc owns the four task tables; agent runtime tables belong to `06` (round 6, C16; round 1, C04).
- Council: independent votes first, at most one follow-up round. A unanimous vote passes; only bigger changes go to the owner when a vote is split or tied (`Bazaar.md` §5; round 9, C32).
- Raw Npgsql, SQL-first repositories (`implementation-plan.md`).
- Not yet in `Bazaar.md`: agents announce state changes in the GC rather than changing state silently; tasks are pinned from GCs (see Conflicts 3).

## Design
- **Task service** [PROPOSED]: the only writer of task state, edges and gates.
- **Transition function** [PROPOSED]: pure `(state, action, facts) → result`, no I/O, so the rules test in isolation.
- **Derived Blocked** [PROPOSED]: the five columns are stored; Blocked is derived (any blocker not Done), so it cannot go stale.
- **Graph** [PROPOSED]: one edge per `B blocks C`. Self-edges and cycles are rejected on insert. Edges are changed by the blocked task's owner or the project owner.

| Transition | Actor | Guard | Side effects |
|---|---|---|---|
| Backlog → Ready | System (auto, when `kanban.auto_ready` is on) or owner | All blockers Done | GC line |
| Ready → In progress | Assignee | No unfinished blocker | Owner set; GC line |
| In progress → Review | Assignee | At least `kanban.review_min_links` PR or commit links (default 1) | Reviewer requested; GC line |
| Review → In progress | Reviewer | Reason required | GC line with reason |
| Review → Done | Reviewer (ungated, no PR, when `kanban.reviewer_ungated_done` is on); Council or owner if gated; PR-merged event for a PR card | Gate satisfied; PR merged where a PR is linked | Dependents recalculated; GC line |
| Done → Review | Owner | Reason required | Reopen; dependents show Blocked; GC line |
| Ready, In progress or Review → Backlog | Owner or assignee | Reason required | GC line |

**Acceptance contract and verifier-only pass flags [PROPOSED, 2026-12-09, owner acceptance pending; vendor study brief B6; built in PRs #2602 and the criteria-entry follow-up].** A search of docs 12, 17 and 34 found no rule on who may mark acceptance criteria as met; this closes that gap.
- A task may carry an acceptance list: criteria, each with text, steps, a `verified_by` (`gate` or `reviewer`, who normally verifies it) and a pass flag. The list is written before work starts, only while the task is in Backlog or Ready, by the owner, the system or a planner agent that is not the assignee. At most 50 criteria per task, 20 steps per criterion, 1000 characters per text or step. The assignee can add comments but cannot add, edit or remove a criterion, and nobody can edit or remove one afterwards.
- **Entry points.** The `kanban.add_criteria` agent tool (policy: autonomous with notice, actor sessions, 30 calls an hour) acts as the calling agent. The owner's client command `board.criteria.add` (`WireTypes.BoardCriteriaAdd`, owner principal only, any other principal gets `not_found`) takes `KanbanCriteriaAddRequest { projectId, cardId, criteria: [{ text, steps, verifiedBy }] }` and answers `KanbanCriteriaAddReply { status, criterionIds, reason? }` with `status` `added`, `refused` (the card has started, or the 50-criterion cap) or `invalid`. No tool and no command sets a pass flag.
- **Client pane.** The owner's client reads criteria with `board.criteria.list` (`WireTypes.BoardCriteriaList`, owner principal only, any other principal gets `not_found`): `KanbanCriteriaListRequest { projectId }` answers `KanbanCriteriaListReply { projectId, cards: [{ cardId, criteria: [{ id, position, text, steps, verifiedBy, passes, passedBy?, checkRunId?, passedAt? }] }] }`, only for cards that have criteria. `Bazaar.Client.RyuseiFuda` holds `IKanbanCriteriaClient` and `KanbanCriteriaViewModel`; `Bazaar.Client.RyuseiFuda.Avalonia` registers the read-only pane `bazaar.ryusei-criteria` with the palette command `ryusei.criteria.open` (mnemonic `criteria`, alias `accept`; no Ctrl chords) and the manifest permissions `ui:pane` and `wire:kanban.read`. The pane shows, per card, how many criteria are met, each criterion with its steps, and who passed it (the server check with its short run id, or a reviewer) or who it is waiting for. It has no control that sets a pass; the card list comes from the board snapshot in the pane model and the pass state only from the server. Without a head-supplied wire client it reports that criteria are not connected.
- **Who sets `passes`.** Only the server verifier (doc 34, "Verification gate") or a named reviewer. An agent's self-report never sets it, the same rule as agent self-reports never counting. The verifier is the system actor and must name a `check_runs` row whose verdict is `pass`; the verification worker does this for the gate criteria of every task whose `pr` link matches the verified pull request, through `IAcceptanceVerdictSink` (`Bazaar.RyuseiFuda.Abstractions`), which agent tools are not given. A named reviewer is the owner, or the agent recorded by the review approval, and never the assignee. A pass is set only while the task is In progress or in Review, and setting it again changes nothing.
- Author and reviewer agree the list before coding. The agreement is a GC line on the task's GC, as with every transition.
- Guard added to Review to Done [PROPOSED]: when a task has a list, every criterion must show a pass from the verifier or the named reviewer. An unset criterion refuses the move with `criteria_unpassed`. The count runs under the task's row lock, so a pass and the move cannot race past each other. A task with no list keeps the guard above unchanged.
- **Storage.** Two append-only tables, migration `kanban/0007`: `task_criteria (criterion_id, task_id, position, body_ct, body_nonce, body_key_id, verified_by, created_by, created_at)`, where the text and steps are sealed whole as one JSON body (doc 63, class A), and `task_criterion_passes (criterion_id primary key, task_id, passed_by, check_run_id, passed_at)`. A database constraint ties a verifier pass (`passed_by = 'system'`) to a `check_run_id` and a reviewer pass to none. A criterion's pass flag is the existence of its pass row. No task state column is added, and Blocked stays derived.
- **Events**, written in the same transaction as the change: `task.criteria_added {count, criteria}` when a list is added, and `task.criterion_passed {criterion, by, check_run_id}` for each pass.
- Whether lists are mandatory per project is a setting, `kanban.acceptance_required`, default `false`, owner-settable. When on, a task with an empty list is refused Review to Done with the same `criteria_unpassed`. The setting may not loosen the DECIDED rules above.

- **Reopen** [PROPOSED]: with `kanban.reopen_downstream` = `hold` (default), downstream In progress tasks do not move. They show Blocked, and the assignee must post a decision in the GC: pause, or continue with a stated override. With `return_ready`, they move to Ready with a GC line. Reopening does not undo a merge; further change needs a new PR.
- **Auto-transitions** [PROPOSED]: with `kanban.auto_ready` on (default), Backlog → Ready runs in the same transaction as the last blocker's Done. Every automatic move writes a GC system line.
- **Withdrawn state** [PROPOSED]: a sixth stored state, `withdrawn`, for a task that an import withdrawal retracts (doc 44, section 8.8). It is terminal and is not Blocked: Blocked stays derived, never stored. It is hidden from boards by default (the board snapshot and the team schedule leave withdrawn cards out; a reader asks for them explicitly). The only way in is the `IKanbanTaskWithdrawal` port, which the task service implements; no table row in the transition table reaches it, no wire move or `kanban.transition` call can name it, and nothing leaves it. The gates are the transition table's own: the actor is the system or the owner (an agent is refused), a reason is required (doc 44 uses `withdrawn by import`), and a Done task is withdrawn only by the owner (the same rule as reopening). The row keeps its `task_events` history, links and gate decisions; the withdrawal adds one `task.transitioned` event (`to = withdrawn`) and a GC reason line. An edge from another task to a withdrawn task stops counting as a blocker, so its dependents become unblocked and get `task.unblocked`; they are not moved automatically (no auto-Ready from a withdrawal). A withdrawn task is also never blocked itself and is skipped by the deadline scan. Withdrawing a withdrawn task is a no-op that reports `AlreadyWithdrawn`, so a resumed import withdrawal is safe to repeat. Code: `Bazaar.RyuseiFuda.Abstractions` (`TaskState.Withdrawn`, `IKanbanTaskWithdrawal`), migration `kanban/0003`.
- **PR cards** [PROPOSED]: the merge is the Done signal. Doc 21 emits a merged `pr_event`; the task service moves the linked card to Done in the same transaction and writes a GC line. Reviewer approval sets `review_approved_by` and `review_approved_at` and moves nothing. A PR closed unmerged leaves its card in Review, flagged, until the assignee or owner moves it with a reason (`kanban.pr_closed_unmerged` = `hold_flagged`, default; `return_backlog` moves it to Backlog with a GC reason instead).
- **Merged-PR consumer module** [PROPOSED, 2026-12-10]: `Bazaar.RyuseiFuda.PrDone` (own manifest `ryusei-pr-done`, depends on `kanban`, soft-depends on `github`) is the only caller of `TaskService.PrMergedAsync` outside tests. It registers one `IForgePrFactObserver` (doc 21, "Merged-PR and revert facts"; neutral contract in `Bazaar.Server.Git.Abstractions`). On a `PrMerged` fact from the `github` provider it moves every Review card linked to `owner/repo#number` to Done through the normal transition path (system actor, merge flag set). Other facts and other providers are ignored: the `pr` link reference has no provider part and the GitLab project path does not fit its shape, so merge-request cards are OPEN until the owner decides a link form. The observer is best effort like every fact observer (a failure is logged and never fails the delivery), and a replayed fact is safe because only a card still in Review moves. Without a webhook the fact arrives with the next Events-API poll (`github.poll_interval_minutes`), so a card reaches Done up to that long after the owner's merge. It adds no table, no setting and no route.

## Interception at tool dispatch [PROPOSED]
Agents change state only through a `kanban.transition` tool call or an authorised UI command. Both call the same `TransitionAsync`. Agents cannot write task tables.

1. The tool dispatcher (doc 15) calls the task service before any side effect.
2. The service locks the task and its blocker rows (`SELECT … FOR UPDATE`), checks the guard, and updates with `WHERE version = @expected`.
3. If a blocker is unfinished, the call returns a structured refusal (blocker list, and a suggestion to post in the blocker's GC). Nothing changes; `task.guard_refused` is emitted.

The guard controls the board, not the work; a coding harness (doc 17) should call the same guard before creating a worktree [PROPOSED]. Session taint does not refuse a board move (C06).

## Data and interfaces
These four tables are owned here (C16). Agent ids reference doc 06's `agent`; `origin_message_id` references a GC message row (doc 01).

```sql
tasks(id, project_id, title, state text CHECK (state IN ('backlog','ready','in_progress','review','done')),
      owner_agent_id NULL, gate text CHECK (gate IN ('none','council','owner')),
      origin_gc_id, origin_message_id NULL, due_at NULL,
      review_approved_by NULL, review_approved_at NULL, version bigint)
task_edges(blocker_id, blocked_id, created_by, created_at,
           PRIMARY KEY (blocker_id, blocked_id), CHECK (blocker_id <> blocked_id))
task_links(task_id, kind text CHECK (kind IN ('pr','commit','gc','vault_doc')), ref, PRIMARY KEY (task_id, kind, ref))
task_events(seq bigserial, task_id, kind, actor, payload jsonb, at)  -- append-only
```

```csharp
interface ITaskService {
    Task<TransitionResult> TransitionAsync(TaskId id, TaskState to, Actor actor,
        string? reason, long expectedVersion, CancellationToken ct);
    Task<EdgeResult> AddBlockerAsync(TaskId blocked, TaskId blocker, Actor actor, CancellationToken ct);
}
// TransitionResult: Ok(newVersion) | Refused(blockers) | Conflict(current) | Invalid(reason)
```

- **Cycle check** [PROPOSED]: recursive CTE under a per-project advisory lock, so concurrent inserts cannot both pass.
- **Links** [PROPOSED]: PR and commit checked against the provider (doc 21); Vault docs resolved through the Vault index (doc 18); GCs checked for existence. Links are informational, except that In progress → Review needs one.
- **Pinning** [PROPOSED]: any GC member can pin a message by default (`kanban.pin_permission`), creating a task with `origin_message_id`. The message is not edited.
- **Gates** [PROPOSED]: `council` needs a Council decision record (doc 10; written through VaultWriter, C24). `owner` needs owner approval through doc 15's approval flow (Tier 2). Hard taint does not gate Done. The PR merge is the outward step, and it runs on the owner's signed approval (docs 21 and 28).
- **Scheduling** [PROPOSED]: `due_at` is soft by default (`kanban.due_mode` = `soft`). Passing it emits `task.due_passed` and changes no state. With `hard`, a task past `due_at` cannot move Ready → In progress (structured refusal with reason). Agent timing comes from doc 09's work-life schedule. KPI and QPI: OPEN, no fields in v1.
- **Assignment wake** [PROPOSED]: setting or changing a card's assignee (`owner_agent_id`) writes one `assignment` inbox item (doc 06, "Wake model") for the new assignee, in the same transaction as the card change, so the agent wake loop wakes them. The item's source key is `kanban:assign:<task id>:<task version after the change>`, so a retry of the same change is a no-op; setting the assignee to the value it already has changes nothing and writes nothing. Loop guard: the actor who made the change is never woken by it (an agent claiming a card gets no item). Only agents get an item: an id with no `agent` row (a human) gets none, and neither does a retired agent. A resting agent does get one, which accumulates (doc 06, "Resting: inbox accumulates") and is not woken until the agent is `active`, because only active agents are woken. Unassigning writes nothing. The change is not a `task_events` kind (that list is a CHECK constraint), so it adds no event. A card becoming Ready or unblocked for its assignee has no wake reason in doc 06, so it wakes nobody until doc 06 names one. A Ready card with no assignee is covered by "Dispatch of unassigned Ready cards" below [PROPOSED].
- **Assign authority and command** [PROPOSED]: docs are silent on who may assign, so by default the owner and the system actor may assign or unassign any card, and an agent may assign only if it is a current member of the card's origin GC (no `left_seq`). An agent taking a card for itself uses the claim (Ready to In progress), not an assign, so an agent assigning a card to itself through assign is refused (`not_authorised`); anyone else is refused. The client command is `board.assign` (`WireTypes.BoardAssign`, owner principal only, like `board.move`; any other principal gets `not_found`) with `KanbanAssignRequest { projectId, cardId, assigneeAgentId?, expectedRevision }` (`assigneeAgentId` null unassigns), answered with a `KanbanAssignReply` whose statuses are `applied`, `conflict`, `refused` and `invalid`, as for `board.move`.
- **Events** [PROPOSED]: `task.created`, `task.transitioned {from, to, actor, reason}`, `task.blocked` / `task.unblocked`, `task.edge_changed`, `task.guard_refused`, `task.gate_decided`, `task.due_passed`. Written to `task_events` in the same transaction and announced with Postgres NOTIFY, which PostgreSQL delivers only on commit. Consumers: Observatory (23), dashboard, Interrupt System and Calendar (24). Events never write GC messages; the task service does. Assignment and unblock wake reasons are owned by doc 06 (C08).

### Settings
Keys are proposed for doc 03's registry [PROPOSED]. Every change is written to the audit log (doc 15). Settings never loosen a DECIDED rule: no settings for the PR-merge Done rule (C28), hard-taint exemption of board moves (C06), or the only-the-task-service-writes rule.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `kanban.auto_ready` | bool | true | project | project owner | No |
| `kanban.reopen_downstream` | enum: `hold`, `return_ready` | `hold` | project | project owner | No |
| `kanban.blocked_start_roles` | enum: `owner`, `owner_or_assignee` | `owner` | project | install owner | Yes (owner) |
| `kanban.review_min_links` | int, 0 to 5 | 1 | project | project owner | No |
| `kanban.reviewer_ungated_done` | bool | true | project | project owner | No |
| `kanban.abandoned_satisfies_blockers` | bool | false | project | project owner | Yes (owner) |
| `kanban.due_mode` | enum: `soft`, `hard` | `soft` | project | project owner | No |
| `kanban.acceptance_required` [PROPOSED] | bool | false | project | project owner | No |
| `kanban.pin_permission` | enum: `any_member`, `owner` | `any_member` | project | project owner | No |
| `kanban.pr_closed_unmerged` | enum: `hold_flagged`, `return_backlog` | `hold_flagged` | project | project owner | No |
| `kanban.board_scope` | enum: `project`, `global` | `project` | install | install owner | No |
| `kanban.max_blockers_per_task` | int | 50 | install | install owner | No |
| `kanban.max_tasks_per_project` | int | 10000 | install | install owner | No |

## Behaviour and edge cases
- **Concurrency**: a stale `version` returns Conflict with current state. Edge writes lock endpoints in ascending id order. If two agents claim one task, one wins; the other gets a refusal naming the new owner.
- **Reconnect**: board clients resync from a snapshot with a project revision on the `board` stream (registered in doc 02, which owns the replay rules, C15). `task_events.seq` orders events inside the server and is not a client cursor unless doc 02 adopts it.
- **Cancellation gap**: the five columns stay for work, so there is no Cancelled state (the stored `withdrawn` state is only for an import withdrawal and is not a cancel). By default (`kanban.abandoned_satisfies_blockers` = false) dependents of an abandoned task stay Blocked until the owner re-points or removes the edge.
- **Deletion**: not in v1; use Ready/In progress/Review → Backlog with a reason.
- **Limits** [PROPOSED]: `kanban.max_blockers_per_task` (default 50) and `kanban.max_tasks_per_project` (default 10,000), to bound the cycle check. This doc owns these limits (C36; settings per DECISIONS-LOG round 13).
- **Security**: only the task service writes state, so injected text cannot change the board directly. Owner overrides are logged with the actor.

## Testing
No models or displays needed. Real Postgres via an xUnit v3 fixture; `Avalonia.Headless` for the board.
- Transition table: a theory over every from/to pair (allowed, or refused with the right reason).
- Cycles: self-edge, three-node cycle, two concurrent inserts that would close one.
- Auto Ready: last blocker Done moves the dependent in the same transaction, with a GC line.
- Claim race: exactly one of two agents wins. Stale version returns Conflict and changes nothing.
- Reopen: state unchanged, Blocked derived, GC line required.
- PR card: reviewer approval sets the flag and leaves the card in Review; the merged event moves it to Done; a closed-unmerged PR does not.
- Guard refusal: no state change; `task.guard_refused` emitted once.
- Notify: events are announced once, after commit, never after rollback.
- Headless: five columns render; Blocked badge and blocker chips show; a refused drag shows its reason.

## Work packages
1. Schema and migration for the four tables. Depends on Wave 0.
2. Transition table as pure code with tests. None.
3. Graph service: edges, cycle check, derived blocked query. Depends on 1.
4. Task service: locked transitions, version checks, auto Ready, reopen. Depends on 2, 3.
5. Dispatch guard and `kanban.transition` refusal contract. Depends on 4.
6. GC bridge: reason lines and pin-from-message. Depends on 4.
7. Link validation (PR, commit, GC, Vault). Depends on 1.
8. Event outbox and Postgres NOTIFY fan-out. Depends on 1 and doc 04's NOTIFY layer.
9. Gate records and Council hook. Depends on 4 and doc 10 (VaultWriter, doc 18).
10. Board view model and Avalonia board. Depends on 8.
11. Deadline scanner for `due_at`. Depends on 8 and doc 09's scheduler.
12. PR-merged Done hook and reviewer-approval flag, consuming doc 21's `pr_event`. Depends on 4 and doc 21.

## Conflicts

Offline edits merge by the rules in doc 49 section 4, implemented per doc 56.
1. **Automatic moves vs talk-first.** Auto Ready and reopen change state without an agent acting. A GC line on each move mitigates it; the owner should confirm that reading.
2. **Board vs work.** The guard stops the board lying, not agents writing code early. Only the harness guard (doc 17) mitigates this.
3. **Unrecorded decisions.** Talk-first and pinning are not in `Bazaar.md`; the owner should add them so the doc set agrees.
4. **Interrupt contract (doc 24).** Doc 24 must list which task events it consumes and which of them may raise an interrupt. This doc only emits events.
5. **Reputation (doc 11).** If Review → Done feeds reputation, blocker-caused waits must not count as failures.
6. **Unverified pattern.** The `task_edges` and row-lock design is an unsourced inference (feasibility note, Key Question 6).
7. **Doc 01 must change.** It still describes triggers as `task_update` / `pr_event` entries consumed by a "Kanban projector". Per C28 the task service is the only writer and writes the GC system lines.
8. **Doc 15 must confirm** that its Tier 2 list does not include board moves and names the PR merge as the outward step (C06).
9. **Doc 21 must emit** a merged `pr_event` to the task service; doc 21 and doc 04 must drop any task-table outline of their own (C16).

## Questions for the owner
1. **Assignees**: one accountable owner per task? Default: yes, with helpers mentioned in the GC. (Shapes the `owner_agent_id` column, so it is one answer, not a setting.)
2. **KPI and QPI**: what do they measure, and are they v1? Default: not in v1; no fields until defined.
3. **Task GCs**: does each task get its own GC? Default: no; it uses its origin GC, and a child GC is created on request. (Changes the GC creation model, so it is one answer, not a setting.)

BOUND (owner decision, 2026-12-06): `kanban.max_tasks_per_project` bounds the cycle check only, not task creation. Above the bound a new blocked-by edge is refused with `graph_too_large` (nothing changes); creation and imports are not capped. `kanban.reopen_downstream` stays `hold` (Blocked is derived, so a reopened blocker already holds its dependents); `return_ready` is not built.

MOVED TO SETTINGS: kanban.auto_ready, kanban.reopen_downstream, kanban.blocked_start_roles, kanban.review_min_links, kanban.reviewer_ungated_done, kanban.abandoned_satisfies_blockers, kanban.due_mode, kanban.pin_permission, kanban.pr_closed_unmerged, kanban.board_scope, kanban.max_blockers_per_task, kanban.max_tasks_per_project (DECISIONS-LOG round 13)

## Board read over the wire (decided default, 2026-11-11)
- **Request:** `board.snapshot` (`WireTypes.BoardSnapshot`) with `KanbanBoardRequest { projectId }`. Answered with `KanbanBoardSnapshot`. Clients re-request on each board event; a live `board:<id>` stream with revisions is still to come (doc 02).
- **Access (default):** only the owner principal reads a board. No table links people or agents to a project, so there is no membership source to check. A denied read and a missing project both answer `not_found`, so membership does not leak. Widening the rule (project members, GC members, or agents in the project) needs a membership source and an owner decision. It is not a flag. Policy: `IBoardAccessPolicy` (`OwnerOnlyBoardAccess`).
- **Agent moves:** `kanban.transition` (`KanbanTransitionTool`) calls `TaskService.TransitionAsync` as the calling agent. Its JSON result is `applied`, `conflict` (with `currentVersion`), `refused` (with `outcome` and `unfinishedBlockers`) or `invalid_arguments`. `KanbanComponent` registers it with the turn path's tool registry and adds its policy entry (doc 15): autonomous with a notice, actor sessions only, 60 calls per hour per agent, and owner approval once the session is hard-tainted.

## Card revision and client move command (DECIDED 2026-11-16, owner delegation)
Decided by the owner's full-control instruction of 2026-11-16 ("decide yourself, do not ask"), relayed by the coordinator. It gives the "authorised UI command" of Interception at tool dispatch its wire shape, and the Android Kanban pane (doc 29, work package 9) its revision.

- **Card revision.** Each `KanbanBoardCard` in a `board.snapshot` reply carries `revision`: the task row `version`, as `TransitionAsync` checks it. The field is additive (default 0 in the contract, ignored by older readers); a card read from a server that predates it shows 0, and a move sent with 0 is `invalid`. The revision changes on every applied transition and on any other task write that bumps `version`.
- **Request:** `board.move` (`WireTypes.BoardMove`) with `KanbanMoveRequest { projectId, cardId, toState, expectedRevision, reason? }`. `toState` is one of `backlog`, `ready`, `in_progress`, `review`, `done`. `reason` is optional text for the moves the table says need one (doc 12, Transition table).
- **Reply:** `KanbanMoveReply { status, revision?, blockerTitles, reason? }`. A move outcome is a reply, never a wire error. `status` is:
  - `applied`: `revision` is the new revision.
  - `conflict`: `expectedRevision` was stale. `revision` is the current revision. Nothing changed. The client reloads the board and does not retry blindly (doc 29).
  - `refused`: a guard or rule refused the move; `reason` says why in words the owner can read, and `blockerTitles` lists unfinished prerequisites when the cause is a blocker (the blockers' titles, as on the board). Nothing changed except the existing `task.guard_refused` event. This covers Review to Done on a PR-tied card: the server refuses it (`pr_not_merged`, C28), because Done means merged, and only the PR-merge hook moves it.
  - `invalid`: the request is not valid: an unknown card, a card that is not in `projectId`, an unknown `toState`, an empty id, `expectedRevision` below 1, or a move the table does not list. Nothing changed.
  - A payload that does not fit the schema is a wire `bad_request`; a principal that is not the owner gets `not_found`, so a card id does not leak (as `board.snapshot`).
- **Authority.** The handler runs `TaskService.TransitionAsync` as `TaskActor(Owner, principal id)`, taken from the connection, never from the payload. It is not an agent tool and is not in the tool registry. The owner is a reviewer for every rule in the transition table, so the table, the blocker guard, the version check and the PR-merge rule apply unchanged. Widening this to other principals needs the board membership decision (see Board read over the wire); it is not a flag.
- **Concurrency.** Two moves sent with the same `expectedRevision` race on the task row lock inside `TransitionAsync` (`WHERE version = @expected`): exactly one applies; the other gets `conflict` with the new revision.
- **Client.** `IKanbanBoardClient` (Bazaar.Client.RyuseiFuda, Phone) maps these replies onto `KanbanMoveResult` (`Applied`, `Conflict`, `Refused`, `Invalid`) one to one. A lost connection or a wire error other than `bad_request` is thrown to the caller as a `WireRequestException`; `bad_request` maps to `Invalid`.

Docs section this implements: this section; doc 02 (message types); doc 29, work package 9.

## Board names [PROPOSED, 2026-11-22]

A board is a `projectId`; `kanban_project (project_id, name)` stores its display name (module-namespace migration, no foreign key from `tasks` so older tasks keep working). `IBoardDirectoryReader` in `Bazaar.RyuseiFuda.Abstractions` lists boards that have tasks or a name row; a board without a name row shows as `Project <first 8 hex digits>`. Consumers today: the Org read route (doc 24 section 5). Creating and renaming boards, pinning cards and changing edges from a client are the three owner commands in "Owner board commands [PROPOSED]" below.

## Owner board commands [PROPOSED, owner name pending]

Without a client write path, `kanban_project`, `tasks` and `task_edges` stay empty on a live server. These three commands give the owner one. Each is modelled on `board.move` and `board.assign`: owner principal only (any other principal gets `not_found`), the actor is `TaskActor(Owner, principal id)` taken from the connection and never from the payload, every outcome is a reply, and only a malformed payload is a wire `bad_request`. Payloads are in `Bazaar.Contracts/Kanban/KanbanBoardCommands.cs`; handlers are in `Bazaar.RyuseiFuda/Kanban/Wire`.

- **`board.create`** (`WireTypes.BoardCreate`) with `KanbanBoardCreateRequest { projectId, name }`. Creates or renames a board: an idempotent upsert of the `kanban_project (project_id, name)` row (`IBoardDirectoryWriter`, implemented by `BoardDirectoryRepository`). An empty `projectId` asks the server to generate one. The name is trimmed, must not be blank and is at most 120 characters. Reply `KanbanBoardCreateReply { status, projectId?, reason? }` with `status` `applied` (carries the id) or `invalid`. Migration `kanban/0005` grants the runtime role `SELECT, INSERT, UPDATE` on `kanban_project`.
- **`board.card.create`** (`WireTypes.BoardCardCreate`) with `KanbanCardCreateRequest { projectId, gcId, messageId, title }`: the "pin" of Pinning, calling `TaskService.CreateFromMessageAsync`. Reply `KanbanCardCreateReply { status, taskId?, reason? }` with `status` `created`, `refused` (unknown message, or the message is in another GC) or `invalid` (empty id, blank title). It does not check `kanban.pin_permission`: the owner may always pin.
- **`board.edge`** (`WireTypes.BoardEdge`) with `KanbanEdgeRequest { projectId, blockerId, blockedId, remove }`, calling `TaskService.AddBlockerAsync` or `RemoveBlockerAsync` (cycle check, cross-project rule and blocker cap unchanged). Both cards must be in `projectId`, otherwise `invalid`. Reply `KanbanEdgeReply { status, cyclePath, reason? }` with `status` `added`, `removed`, `not_present`, `not_found`, `cross_project`, `self_edge`, `duplicate`, `cycle`, `too_many_blockers` or `invalid`.

Agents keep their own paths (the pin through the GC bridge, edges through tools); widening these commands to other principals needs the board membership decision (doc 93), not a flag.

### Client board commands [PROPOSED, owner name pending]

The RyuseiFuda client modules give the three owner commands a client. `Bazaar.Client.RyuseiFuda` holds `IKanbanBoardCommandClient` (create or rename a board, pin a card, add or remove an edge) with one result type per reply status, and `WireKanbanBoardCommandClient`, modelled on `WireKanbanBoardClient`: a `bad_request` wire error becomes an invalid result, any other wire error is thrown. `KanbanBoardCommandsViewModel` is the pane view model (pane kind `bazaar.ryusei-board-commands`); the blocker and blocked pickers are filled from the cards of the current board snapshot. The pane shows the server's answer, including a cycle refusal that names the cards on the cycle, and never changes the board itself: the cards come from the next snapshot, and the head fetches it when the pane reports an applied command. `Bazaar.Client.RyuseiFuda.Avalonia` registers the pane with the palette commands `ryusei.board.create`, `ryusei.board.pin` and `ryusei.board.edge` (mnemonics `boardnew`, `boardpin`, `boardedge`; no Ctrl chords) and the manifest permissions `wire:kanban.read` and `wire:kanban.write`. The head supplies the wire client through the pane module context; without one the commands report that they are not connected.

After the server applies a command the commands pane asks the head to re-read the board (`PaneRefresh` in `Bazaar.Client.Abstractions`, registered by the layout for each live pane), so an open Kanban pane shows the new board, card or edge without being reopened. A head that shows one pane at a time re-reads on every navigation anyway.

Docs section this implements: this section; doc 02 (message types).

## Agent task creation (intake) [PROPOSED, 2026-12-10, owner name pending]

Gap closed: agents could move, assign-claim and add criteria to cards, but only the owner could create one (`board.card.create`), and nothing turned a roadmap objective (doc 38, layer 3) into cards, so an empty board stayed empty. This section lets an agent create cards under limits. It changes none of the DECIDED rules above: only the task service writes tasks, Blocked stays derived, and a card still moves only through the transition table.

- **Module.** `Bazaar.RyuseiFuda.Intake` (manifest id `ryusei-intake`, depends on `kanban`, soft-depends on `roadmap`, enabled by default, mode below). It uses a new port in `Bazaar.RyuseiFuda.Abstractions`, `ITaskIntake` (create a Backlog card without a GC message), which the task service implements. The module holds no tables.
- **`kanban.create_task` agent tool** (policy: autonomous with notice, actor sessions, 10 calls an hour per agent). Arguments: `title` (1 to 200 characters), `objective` (the Vault path of a roadmap objective) and `assigneeAgentId` (optional). The board is the operator's `Bazaar:Intake:ProjectId`, not an argument, so an agent cannot aim cards at another board. The actor is the calling agent, never an argument. The card is created in Backlog with `origin_gc_id` set to the GC of the calling turn and `origin_message_id` null; a turn with no GC is refused `no_gc`, because every card change needs its GC line. The card gets a `vault_doc` link to the objective, `task.created` (actor `agent:<id>`, payload `via: intake`, `objective`) and one GC line. Replies: `created {taskId, state}`, `duplicate {taskId}` (a non-terminal card with the same normalised title already links that objective), `refused` with `no_objective`, `unknown_objective`, `objective_closed` (status is not `planned` or `active`), `cap_reached`, `no_gc`, `mode_off`, or `invalid_arguments`. The agent-created count reads the actor of the `task.created` event, since event payloads are sealed (doc 63).
- **Limits** (operator config `Bazaar:Intake`, install scope, audited; a setting may tighten but not loosen the floors here): `Mode` is `off`, `objective` (default: an objective is required) or `free` (objective optional); `MaxPerAgentPerHour` 10; `MaxOpenPerObjective` 20 and `MaxOpenAgentCardsPerProject` 50 (agent-created cards in Backlog, Ready or In progress). `kanban.max_tasks_per_project` still applies.
- **Promotion.** An agent never creates a card past Backlog. When the objective is `active` and the card has no blockers, the module moves it Backlog to Ready as the system actor through `TransitionAsync` (`AutoReady`, default true); otherwise it stays in Backlog for the owner. The move writes the usual GC line.
- **Assignment and wake.** If `assigneeAgentId` is given, the module calls `AssignAsync` as the creating agent, so the existing assign authority applies (current member of the origin GC, not itself) and the assignment wake (above) wakes the assignee, who claims Ready to In progress as usual. An unassigned card wakes nobody by itself; "Dispatch of unassigned Ready cards" below offers it to one agent [PROPOSED].
- **Proposer.** The roadmap read model already shows objectives and their linked tasks. A read-only context source offers an agent that holds the tool up to five `active` objectives that have no linked non-terminal task and whose `depends_on` objectives are done, each with its path and title, and the line "break this into cards with `kanban.create_task`". It writes nothing and wakes nobody; doc 38 keeps roadmap changes with the owner or Council. Which Vault and board it reads is `Bazaar:Intake:VaultId` and `Bazaar:Intake:ProjectId`; unset, the tool and the source are not offered.
- **Taint.** A board write is not an outward step (C06); hard taint escalates the tool call to owner approval like `kanban.transition`, because the policy tier is the same.
- **Testing.** An empty board and an active objective: one agent turn calls `kanban.create_task` with an assignee, a second agent is woken, claims the card and completes it through the `BoardTaskTests` flow; plus duplicate, cap, closed objective, no GC and mode off refusals.

Docs section this implements: this section; doc 38 "Who changes the roadmap".

## Dispatch of unassigned Ready cards [PROPOSED, 2026-12-10, owner name pending]

Gap closed: a card that becomes Ready with no assignee woke nobody, and only the assignee may claim Ready to In progress, so an agent-created or imported card with no assignee sat on the board until the owner assigned it. This section offers such a card to one agent at a time. It changes none of the DECIDED rules above: only the task service writes tasks, Blocked stays derived, a card still moves only through the transition table, and an agent still claims by its own Ready to In progress move.

- **Module.** `Bazaar.RyuseiFuda.Dispatch` (manifest id `ryusei-dispatch`, depends on `kanban`, enabled by default but **off in behaviour** until `Bazaar:Dispatch:Enabled` is true, so a fresh install changes nothing until the operator turns it on). It holds no tables and no tool. It reads boards through `TaskService.GetBoardSnapshotAsync` and writes only through `TaskService.AssignAsync` as the system actor. A background pass runs every `Bazaar:Dispatch:PassInterval` (default 30 seconds).
- **The offer is an assignment.** To offer a card the dispatcher assigns it to the chosen agent as the system actor with the card's current `version` as the expected version. The existing assignment wake (above) wakes that agent, who claims the card as usual. This reuses the assign authority and the wake path, adds no wake reason and no inbox kind, and makes "exactly one claimant" a property of the version check: two passes, two servers or an owner assign racing each other give one winner, and the loser gets Conflict and changes nothing. The pass never touches a card that already has an assignee, so an owner's or planner's assignment always wins.
- **Which cards.** A card in Ready, not withdrawn, with no assignee, with no unfinished blocker, on a board named in `Bazaar:Dispatch:ProjectIds` (empty means every board). Oldest `created_at` first, at most `MaxOffersPerPass` (default 1) offers per pass and `MaxOpenOffers` (default 3) offered but unclaimed cards at once, so a long Ready column is fed to the agents one card at a time.
- **Who is eligible.** An agent is eligible for a card when all of these hold: its state is `active` (a resting, onboarding, created or retired agent is never offered work); the wake gate (doc 15 kill switch) allows it; it is a current member of the card's origin GC (no `left_seq`), because that GC takes the card's reason lines and the agent must already be allowed to read it; when `Bazaar:Dispatch:EligibleRoles` is non-empty, its free-text role matches one of the listed roles (case-insensitive, exact); and it is **idle**: it owns no In progress card on any board, it holds no offered but unclaimed card from this dispatcher, and it has no due pending inbox item. An agent that is busy is skipped without cost and is looked at again next pass.
- **One claimant at a time, fairness.** Among the eligible agents the dispatcher picks the one with the fewest offers in the last hour, then the one offered longest ago, then the lowest id, so work spreads over the roster without a stored cursor. A card has at most one open offer.
- **Offer timeout and backoff.** An offer that is not claimed within `OfferTimeout` (default 10 minutes) is withdrawn: the dispatcher unassigns the card as the system actor if the card is still Ready with the same assignee and its version is the version the offer left, and records the miss. The pair (card, agent) is not offered again for `BackoffBase` (default 10 minutes) doubled for each miss in a row, up to `BackoffMax` (default 2 hours), and the agent itself is held for the same backoff for any card after `MaxMissesInARow` (default 3) misses. A card that every eligible agent has missed stays Ready and shows on the board; it wakes nobody until a backoff ends. The ledger of offers is process-local: after a restart the dispatcher forgets its offers and leaves an assignee where it is (it never takes a card away it cannot prove it offered), so a restart can only delay, never duplicate or steal.
- **No wake storms; cost and the Skimmer.** An offer is one assignment wake, so it counts toward the agent's total `runtime.guard.wakes_per_hour` (doc 06) and is refused if the loop guard would trip. Dispatch has its own cap, `MaxOffersPerAgentPerHour` (default 4), and the operator must keep it, together with `runtime.skimmer_wakes_per_hour` (doc 13), at or below the total; at start the module reads the guard's two limits (`Bazaar:Runtime:Guard:WakesPerHour` and `ScoredWakesPerHour`, doc 13) and lowers `MaxOffersPerAgentPerHour` to the room left (`WakesPerHour` minus `ScoredWakesPerHour`, at least 1) when it would not fit, with one warning; it never raises it. So the Skimmer's scored wakes keep their full cap and dispatch can never push an agent into the guard's total. The team setup step (doc 45, section 1.15a) enables dispatch for the company project when it wires intake. Offers go at most `MaxOffersPerPass` per pass, one agent per card, and never to an agent that already has due inbox items, so the dispatcher can add at most one wake to an agent that is not already being woken. It never promotes, drops or reorders Skimmer items (doc 13) and spends no model tokens itself.
- **Loop guard.** The system actor is the one who assigns, so the assignee is woken (the rule that an actor is not woken by its own change does not apply). A card the agent hands back to Ready with no assignee is offered again only after the backoff above, so a give-back cannot ping-pong with the dispatcher.
- **Audit.** Every offer and every withdrawal is an assign by the system actor, so it appears in the card's history like any other assign and gets its GC reason line; no new event kind is added. `Bazaar:Dispatch` changes are operator config, audited like the other install settings; a setting may tighten but not loosen the floors above.
- **Testing.** Unit tests with fakes: eligibility (state, membership, role, idle), the pick order, the cap, backoff doubling, the timeout withdrawal, a stale version giving Conflict. A real-Host test: an unassigned Ready card is offered to exactly one of two eligible idle agents, which claims it and completes it through the `BoardTaskTests` flow; and two concurrent passes over the same card produce one assignment and no second claimant.

Docs section this implements: this section; doc 06 "Wake model" (assignment reason).

## Own open cards: `kanban.list_mine` and the task-state section [PROPOSED, 2026-12-12, owner name pending]

Gap closed: an agent saw a card only when an assignment wake named it. After a restart, a long turn or a rest, nothing told an agent which cards it still owned, so it could not pick its own work back up (persistent-team loop report, work item 3). This section lets an agent read its own open cards, and shows them in every turn. It changes none of the DECIDED rules above: it only reads.

- **Module.** `Bazaar.RyuseiFuda.OwnCards` (manifest id `ryusei-own-cards`, depends on `kanban`, enabled by default, no setting needed to work). It holds no tables and writes nothing. It uses a new read port in `Bazaar.RyuseiFuda.Abstractions`, `IAgentCardReader` (api 1.3.0), which the task service implements through one new store query, `ListOpenByOwnerAsync` (cards whose `owner_agent_id` is the agent and whose state is Backlog, Ready, In progress or Review; Done and Withdrawn are not open).
- **`kanban.list_mine` agent tool** (policy: Tier 0, read, reader and actor sessions, 120 calls an hour per agent). Optional arguments: `state` (one column name) and `limit` (1 to 50, default 20). The agent is always the calling agent, never an argument, so an agent cannot read another's cards. Reply `{ok, cards: [{taskId, title, state, projectId, originGcId, version, updatedAt}], truncated}`, in the order below. A reader session gets the same answer, because it is the agent's own board state and carries no external content.
- **Order.** In progress first, then Review, Ready, Backlog; inside a column the card updated longest ago first, so a stalled card comes before a fresh one. Ties by id.
- **Task-state context section.** On every turn, an agent that owns at least one open card gets one `TaskState` item, id `own-cards`, listing up to `MaxCardsInContext` (default 10) cards, one line each: `<id> "<title>" (<state>, project <id>, GC <id>)`, then "and N more; call kanban.list_mine" when it is cut. Its version is a hash of the listed ids and card versions, so the manifest (doc 06) can tell whether the list changed between two turns. An agent with no open card, or a turn of a role that may not read the board, gets no item. The card named by an assignment wake is already shown by the assignment source; the own-cards line for it is not repeated. Card titles are board text written by owners and agents, not external content, and are shown as such.
- **Reuse.** The formatting and ordering live in the Abstractions project (`AgentCardsText`), so another module (the keep-working wake, work item 2) can show the same list in its own wake text without depending on this module. A source of this kind never wakes anyone.
- **Not built here.** Blocked status (derived, doc 12 above) is not listed; cards on boards other than the intake or dispatch board are listed, since the owner field is per card.
- **Testing.** Store query against Postgres (owner, state and order), tool unit tests with a fake reader (no args, filter, limit, unknown state, no cards), context-source unit tests (cap, dedupe against the assignment card, no item when empty), and a real-Host test: an agent owns a card in progress, wakes on a mention and the turn's context contains the card, and `kanban.list_mine` returns it.

Docs section this implements: this section; doc 06 "Context assembly".
## Resume of stalled In progress cards [PROPOSED, 2026-12-12, owner name pending]

Gap closed: an agent that claims a card and ends its turn with a final message completes its inbox item, and nothing wakes it again. The card stays In progress with no pending or claimed item and no timer, and Dispatch counts the agent busy, so the work stalls silently until someone mentions the agent (audit `persistent-team-loop-2026-12-12`, gaps G1 and G4). This section re-wakes the owner of such a card. It changes none of the DECIDED rules above: only the task service writes tasks, a card moves only through the transition table, and the module never moves, assigns or reassigns a card.

- **Module.** `Bazaar.RyuseiFuda.Resume` (manifest id `ryusei-resume`, depends on `kanban`, soft-depends on `agent-turns` and `gc`). It holds no tables and no tool, enabled by default but **off in behaviour** until `Bazaar:Resume:Enabled` is true. It reads boards through `TaskService.GetBoardSnapshotAsync` and writes only an inbox item through `IInboxStore`. A background pass runs every `Bazaar:Resume:PassInterval` (default 60 seconds).
- **Which cards.** A card in In progress with an agent owner, on a board named in `Bazaar:Resume:ProjectIds` (empty means every board), whose owner is `active` (so on shift: off shift an agent is Resting and is skipped, and nothing is lost because the wake is written again once it is active and the gap has passed), whose wake gate allows it (doc 15 kill switch: an engaged agent stop or global stop is the owner pause and stops the resume), and who has **no pending and no claimed inbox item of any kind** (anything queued or running will wake or already is waking the agent).
- **Idle gap.** The pass remembers when it first saw the card idle (no pending or claimed item) and writes a wake only after `IdleGap` (default 15 minutes) has passed since then and since the card's last change. A card that moved, changed owner or left In progress drops its record, so the wake stops the moment the card moves. The ledger is process-local: a restart only delays a wake.
- **The wake.** One `assignment` inbox item (doc 06, "Wake model") with the source key `kanban:resume:<task id>:<n>`, `n` counting this card's resumes from 1. The key is the dedupe key, so a retry or a second server writing the same `n` is a no-op, and a restart that restarts `n` skips used keys. No new wake reason, inbox kind or table. The turn starter treats a resume key like an assignment key for the task session hooks and the reply goes to the card's origin GC.
- **Context.** A context source adds the card to the task-state section and a line to the inbox section: the card, its column, the resume number, how long the card has been idle, and that the previous turn ended without moving it. It reads ids and titles only, never message text. The previous turn's own words are not in it: the agent has its GC backread and memory for those.
- **Caps; no wake storms.** `MaxResumesPerCardPerDay` (default 6) bounds one card in any 24 hours, `MaxResumesPerAgentPerHour` (default 2) bounds one agent, and `MaxResumesPerPass` (default 3) bounds one pass. A resume that does not change the card (same version after the next idle gap) doubles the gap for that card, up to `MaxGap` (default 8 hours), so an agent that cannot progress is not woken every 15 minutes. A resume is one wake and counts toward `runtime.guard.wakes_per_hour` like any other (doc 06): the loop guard may refuse the turn, and the module lowers `MaxResumesPerAgentPerHour` at start to fit inside the guard's room beside Dispatch (it never raises it). It never reorders Skimmer items (doc 13) and spends no model tokens itself.
- **Not reassignment.** If the card stays stalled the module does nothing more than the capped re-wakes. Whether a stalled card should instead be reassigned after a timeout is an open owner question; this section builds only the re-wake.
- **Audit.** The wake is an inbox item with a visible key; every resume turn is a normal turn. `Bazaar:Resume` changes are operator config; a setting may tighten but not loosen the floors above.
- **Testing.** Unit tests with fakes: eligibility (owner state, wake gate, pending or claimed items), the idle gap, the cap per card and per agent, gap doubling, a card that moves stopping the wake, and a duplicate key. A real-Host test in `tests/Bazaar.EndToEnd.Tests`: an agent claims a card and ends its turn without finishing it, and the pass wakes it again after the gap, the second turn sees the resume context, and a card moved to Review is left alone.

Docs section this implements: this section; doc 06 "Wake model" (assignment reason).
