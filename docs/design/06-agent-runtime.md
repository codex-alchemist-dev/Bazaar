# Agent Runtime

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 3
Depends on: 01-gc-data-model.md, 04-postgres-schema-and-migrations.md, 05-model-gateway.md, 07-soul-system.md, 08-memory-system.md, 09-work-life-simulation.md, 14-identity-service-and-passport.md, 15-security-taint-and-approvals.md, 16-agent-vms-and-environments.md, 24-company-systems-core.md · Used by: 10-council-and-voting.md, 12-kanban-and-dependencies.md, 13-skimmer-bouncer.md, 17-coding-agent-harness.md, 23-observatory-and-usage.md, 25-company-systems-knowledge.md, 26-fun-systems.md

## Purpose
The runtime inside Bazaar.Server that runs persistent agents: it decides when an agent runs, builds what the model sees, runs the turn loop, executes tools for the agent, and survives crashes. It coordinates nothing itself; agents coordinate in GCs. It owns the agent, turn, step, lease and `inbox_item` tables (C04).

## Decided inputs
- No master orchestrator; GCs are the coordination system; events and reactions serve GCs (CLAUDE.md, Bazaar.md §1–2).
- GCs are append-only (`gc_event`, `gc_message`, `gc_message_version`; 01; round 1, C09). Email is external-only.
- Memory lives in the Vault; Postgres only indexes it (08; round 11, C38).
- Limits are quotas plus the Work-Life Simulation; Resource Economy is REJECTED (CLAUDE.md).
- Each agent has a Windows VM and a Linux VM; the runtime sees only the guest channel (16; round 1, C03).
- Claude lane: owner's Anthropic key and FreeLLMAPI free tokens, by availability; subscription logins never route (round 4, C14).
- Model calls use the `ModelEvent` seam with an `IChatClient` adapter in v1 (05; round 8, C29). Runtime never sees provider keys.
- Taint: external content taints hard; agent text taints softly and only from a tainted source session; Tier 2 is gated on hard taint (15; round 2, C06). Hard taint is a security invariant, not a setting.
- Reader/actor split is v1 for external input (round 6, C18; Question 3). Actor turns never read external content directly.
- Interrupts use 24's per-agent stack (depth 2); only an owner `emergency` interrupt bypasses vacation (round 9, C35).
- A loop-guard trip sends the agents involved to the Psych Ward (26; round 9, C34).
- Skimmer may promote an unmentioned message to wake-now under a cap; it never drops one (13; round 3, C08).
- Promotions, hiring and retirement run as Council votes; split or tied votes on bigger changes go to the owner (10; round 9, C32).
- Credentials come from 14's `ISecretStore`; no secret enters a context or a VM (round 2, C05).
- Personal fields are per-person encrypted from the first migration (round 2, C01).
- Configurability (round 13): plain values and policy choices in this doc are settings (see Settings). Security invariants are not settings and cannot be loosened.

## Design

### Lifecycle [PROPOSED]
| State | Meaning | Entered by |
|---|---|---|
| Created | Agent row, Soul version, model policy, grants | owner, or an approved Council hiring vote (10) |
| Onboarding | Reads Constitution, role brief, objectives and board in one tool-less wake; posts a short introduction in its home GC; read-only grants | the hire (`IHireOnboarding`, see below) |
| Active | Eligible to wake | the onboarding wake is answered; the first `runtime.activation_owner_review_count` activations are owner-reviewed, then automatic |
| Resting | Off-shift, vacation or quota-exhausted; inbox accumulates | 09 schedule, or `RateLimited`/`SpendCapped` from 05 |
| Retired | Never wakes; Soul, memory and history read-only | owner, or a Council vote (10) |

Presence labels (09, C43) are derived from this state and the schedule; they are not stored here.

**Onboarding of hired agents [PROPOSED, 2026-12-12; owner chose "onboarding first" on a decision card].** A Talent Pool hire starts in Created, and nothing used to move it on, so it was never offered a card and never woke. Now the hire itself starts onboarding, and the agent becomes Active only after the onboarding wake has been answered. It never goes straight to Active, even when the owner approved the hire (doc 32 5a).
1. **Start.** The hire path calls `IHireOnboarding.BeginAsync` (Agents.Abstractions; optional, so a host without the module keeps the old behaviour and the agent stays Created). The module `Bazaar.Server.Agents.Onboarding` (id `agent-onboarding`, setting `Bazaar:Onboarding:Enabled`, default true) moves the agent Created to Onboarding (it does nothing for an agent in any other state), makes the agent's home GC (doc 09, "Home GC and wrap-up turn") and enqueues one inbox item of kind `onboarding`: source ref `onboarding:<agent id>`, rank 1 (with a mention), no GC line. The key makes it idempotent.
2. **Wake.** `PeekDueAgentsAsync` lists an Onboarding agent only for a due `onboarding` item; every other item of an Onboarding agent waits until it is Active. The same gates as any wake apply (kill switch, Constitution gate, availability, loop guard, token quota), so an agent hired off shift waits for its first shift (doc 09) and its onboarding wake counts toward `runtime.guard.wakes_per_hour`. The turn is offered **no tools** (read-only is the floor, doc 06 Lifecycle): one model call whose context is the Soul charter (the Constitution is read through the Soul, doc 24), the active roadmap objectives (at most 5, doc 93 section 9), a one-line count per board column with the first cards of Ready and In progress, and the instruction to write a short introduction (who it is, what it read, what it will pick up first) with no @-mentions and no work started. The reply goes to the agent's home GC (`ITurnReplyTarget`).
3. **Finish.** A pass (default every 15 s) activates an Onboarding agent that has a Done `onboarding` item and nothing pending or claimed: Onboarding to Active. Until then the agent is not offered cards by Dispatch (12), the planning round (38) or Revive. A failed turn releases the item, so the next wake retries with the usual backoff; there is no give-up that skips the introduction. An Onboarding agent with no items at all (a crash between the state move and the enqueue) gets the item again.
4. **Soak and proofs.** Hires made in a soak or a proof are onboarded like any other: they introduce themselves in their home GC first, then take cards. A proof that sets the state itself still works (an Active agent ignores the pass).
Open: the first `runtime.activation_owner_review_count` activations are owner-reviewed (Lifecycle table above); for a hire the owner's own approval is taken as that review, owner to confirm. With `constitution.activation_gate` on, an unacknowledged Soul is denied its onboarding wake until it acknowledges (doc 24); no acknowledgement step runs for the agent. A blank reply is not retried.

### Wake model
| Reason | Source | Rule |
|---|---|---|
| Interrupt | 24 stack | Pushed at the next tool boundary; `emergency` bypasses vacation |
| Mention or DM | 01 | Wakes immediately |
| Red-alert call-in | 09, 96 | A red alert repeated unacknowledged calls its owning agent in, even off shift: one `alert_callin` item (source ref `alert:<id>`), ranked with mentions, counted in `runtime.guard.wakes_per_hour`, and the agent rests again after the turn (09, "Red-alert call-in") [PROPOSED, 2026-12-12] |
| Shift wrap-up | 09 | A drain that has open cards to hand over enqueues one `wrap_up` item (source ref `wrapup:<episode>`), ranked with mentions, and lets exactly that wake through while DRAINING; the agent pushes its work in progress and moves its own cards, then the note is posted (09, "Home GC and wrap-up turn") [PROPOSED, 2026-12-13] |
| Onboarding | 06 | A hired agent's first wake: one `onboarding` item (source ref `onboarding:<agent>`), ranked with mentions, the only wake an Onboarding agent takes; no tools are offered (06, "Onboarding of hired agents") [PROPOSED, 2026-12-12] |
| Assignment | 12 | Card assigned, or review requested. An unassigned Ready card is offered to one eligible idle agent by an assignment from the system actor (12, "Dispatch of unassigned Ready cards") [PROPOSED]. An In progress card whose owner has no queued or running wake is re-woken by an assignment item keyed `kanban:resume:<task>:<n>` after an idle gap (12, "Resume of stalled In progress cards") [PROPOSED] |
| Vote request | 10 | A Council ballot is requested; each ballot request is one wake [PROPOSED] |
| Scheduled | 09 | Shift start, reminders |
| Brainstorm | 26 | Lucky mode start; once per opted-in agent per run, instead of a 13 override [PROPOSED] |
| Skimmer-promoted | 13 | Moves a digest item to wake-now early when scored high, under `runtime.skimmer_wakes_per_hour`; never drops |
| Digest | 06 | Batches unmentioned GC activity; cadence in Settings (every 2 simulated working hours and at shift start) |

An unmentioned message is stored and reaches the agent through the digest unless 13 promotes it. Each pending item is one `inbox_item` row; one digest table and one cadence serve all subsystems (C08). Enqueue is idempotent: a unique key on `(agent_id, gc_id, gc_seq, kind)` makes a duplicate enqueue a no-op (13). A wake takes the highest-priority pending items and starts one turn. Priority order [PROPOSED]: interrupt, mention/DM, onboarding, red-alert call-in and shift wrap-up, assignment, vote request, scheduled, brainstorm, Skimmer-promoted, digest. Wake signal uses Postgres NOTIFY with a poll fallback [PROPOSED] (C07).

**Wake producers (built, 2026-11-30).** Every producer lives in its own feature module and writes `inbox_item` rows only through `IInboxStore` (Agents.Abstractions); none reaches into the runtime tables directly. Mention rows come from the GC send path. Digest cadence [PROPOSED, 2026-12-12]: the settings table says `runtime.digest_interval_work_hours` (simulated working hours) and `runtime.digest_at_shift_start`, but the built producer uses the fixed wall-clock `Bazaar:GcDigest:IntervalHours` (default 2) and no shift-start digest. The two disagree until `IDigestCadence` reads the work-life schedule; this is harmless because an item due off shift is held (doc 09) and read in order at shift start. Digest and DM: `Bazaar.Server.GcDigest` reads the GC notify stream and writes one `gc_digest` row per other active agent member for each new human or owner message that does not mention that agent, due at the next digest (`Bazaar:GcDigest:IntervalHours`, default 2; the work-life cadence of 09 replaces `IDigestCadence` later); in a DM it writes the mention/DM reason, due now. An agent's own message never writes a row, and Thinking, Ward, vent, brainstorm and archived GCs write none. Interrupt: `Bazaar.Server.Interrupts` writes one `interrupt` row (dedupe key the frame id) after a push. Assignment: RyuseiFuda (the owner, a planner agent, or the dispatch pass of `Bazaar.RyuseiFuda.Dispatch` for a Ready card with no assignee, 12 [PROPOSED, 2026-12-10]; a dispatch offer is one assignment wake and counts toward `runtime.guard.wakes_per_hour`; the resume pass of `Bazaar.RyuseiFuda.Revive` writes one `assignment` item per stalled In progress card, 12 [PROPOSED, 2026-12-12], counted the same way). Scheduled wakes are the `ryusei_*` kinds below (doc 38), so the older `scheduled` kind has no producer of its own. Vote request: the Council. Skimmer-promoted: the Skimmer, after its shadow gate. A digest wake replies, if it replies, in the GC of its first item. **Restart safety [PROPOSED, 2026-11-30]:** the digest producer keeps its position per GC in `consumer_cursor` (consumer `gc-digest`, doc 01 Consumers) and, on start, reads every GC with a stored cursor to its head, so messages written while the server was down still get digest rows (doc 13 Restart). A GC with no stored cursor is read from the start but only for messages younger than `Bazaar:GcDigest:CatchUpWindowHours` (default 48). Without a cursor store the module degrades to in-memory cursors. Hand-over (doc 15): `Bazaar.Server.HandoverInbox` writes one `handover` row (source ref `handover:<id>`, rank 4 [PROPOSED]) through `IHandoverInbox`, and its context source renders the block from `IActorHandoverDelivery` into the turn's inbox section; with no reader-sessions module the source adds nothing. The turn starter passes the woken items' kind and source ref to the context sources (`InboxItemRef`, ids only), which is how a digest turn is told which GCs have news (`DigestBatcher`).

**Visible pings [PROPOSED, 2026-12-12, owner ruling: GCs are visual; agents communicate by chat: ping, message, attach].** A wake that exists because one agent needs another (a review request, a cover handing a mention on) is a **message in a GC that mentions the target**, never a private inbox item. `Bazaar.Server.GcPing` (manifest id `gc-ping`, no table, no tool, no setting) offers one port, `IGcPinger`: it takes a GC id, the text as typed parts (plain text and `@handle` mention parts, split by the caller), a client message key and the agent whose key seals the body; it resolves the handles against the GC's active members and validates the spans with the same `MentionValidator` an agent post uses (author the system principal), appends a `message` event with source trust `system` and the accepted mentions, and writes the ordinary mention inbox rows. The target wakes on the mention reason, counts toward `runtime.guard.wakes_per_hour`, and sees the text as GC history. A handle that is not an active member of the GC is not mentioned and the result says so (the caller decides; nothing is added to the GC). The key makes it idempotent per (GC, author, key), so a retry posts nothing twice. Users: doc 12 "Peer review of cards in Review" and doc 09 "Cover takes mentions in the open". **Agent-authored half (PROPOSED, 2026-12-12).** The same module also offers `IAgentPinger` (GcPing.Abstractions 1.1.0): the ping an *agent* writes, through the agent post path (loop guard, mention parsing, inbox rows, Soul stamp) with references attached. It checks that the caller and each named agent are current members with handles, puts one `@handle` per named agent in front of the text, enforces a size limit given by the caller and answers `Posted`, `NotAMember`, `TargetNotAMember`, `NoHandle`, `InvalidMessage`, `Refused` (loop guard) or `Unavailable`. `Bazaar.Server.TeamChat` (doc 93 section 10) is its user and keeps no mention code of its own, so there is one place that turns a name into a visible mention. Docs section this implements: this paragraph. Docs section this implements: this paragraph.

**Unmentioned messages and the GC type [PROPOSED, 2026-12-10].** The wake rule of the digest producer is keyed on the GC type, not on the member count: a message in a `dm` GC wakes the agent now as the mention/DM reason, and a message in any other type (a general chat with two members included) writes a `gc_digest` row due at the next digest. The producer needs to know which members are agents, so the GC membership source reads the kind from the `agent` table (an id that is an `agent` row is an agent; any other member is a person). Before this the source labelled every member a person and the producer wrote no row at all. A local dev chat that should wake the agent on every message is therefore created with type `dm`.

**An empty answer is not a completed wake [PROPOSED, 2026-12-10].** A turn started by a GC line whose first model response has no words and no tool call ends as a gateway failure: nothing is posted, the turn is failed, and the claimed items go back to pending with the usual failure backoff (step 8). It never completes the item, because a mention marked done with no reply is a lost wake. A response with no words after a tool call is still a final message (the agent did work and had nothing to say).

Skimmer-promoted wakes count toward the total per-agent wake cap (`runtime.guard.wakes_per_hour`) [PROPOSED]. The Skimmer's own cap (`runtime.skimmer_wakes_per_hour`, default 20) sits inside that total. Its value must not exceed the total.

### Turn loop
1. Claim: take `agent_lease` (one active turn per agent); mark inbox items `claimed`.
2. Assemble context (below).
3. Call the model through the 05 seam, streaming. Persist each response and tool result as a `turn_step` before acting on it.
4. Dispatch tool calls, append results, repeat until a final message, step cap (`runtime.turn_step_cap`), token ceiling, wall clock or interrupt.
5. Post outputs through the GC API (`AppendMessage`), so mention parsing and loop guards apply to agents and humans alike.
6. Commit: mark inbox items done, submit memory proposals, release the lease.

There is no second reply path: mention and DM replies are posted by the turn runner only (the former direct AgentResponder was removed). **Posting with attachments and agent-started chats [PROPOSED, 2026-12-12].** An agent may also post through the tools `gc.start`, `gc.ping` and `kanban.hand_off` of `Bazaar.Server.TeamChat` (doc 93 section 10). They post through the same sink (loop guard, mention parsing, inbox rows), via the additive `IAgentRefPostSink.PostWithRefsAsync` that also writes the message's `entry_ref` attachments; so a hand-off is a visible ping with the card attached, never a hidden queue.

A **reader turn** (`turn.role = reader`) holds external content, has no write tools, and emits a schema-validated hand-over (15). Actor turns receive only the validated fields, tagged with the 15 provenance enum (C20).

### Context assembly [PROPOSED]
| Section | Source | Rule |
|---|---|---|
| System | role, Constitution excerpt, Soul personality, tool schemas | fixed, cache-friendly prefix |
| Memory | Vault notes via 08, ranked by 08's index | top-k with provenance ids (built, 2026-11-30: `Bazaar.Server.Constellation.AgentContext` queries `IMemoryContextService` in process with the trigger message text, one item per hit with title, scope, origin and id; a `Labelled` hit is framed as untrusted quoted data; no trigger, a refusal or a failure gives an empty section) |
| Task state | Kanban card, blockers, PR status; the agent's own open cards (`own-cards`, **PROPOSED 2026-12-12**: up to 10, In progress first, from `Bazaar.RyuseiFuda.OwnCards`, doc 12 "Own open cards") | current only |
| Task state, objective anchor | in a project GC, the active roadmap objectives (`objective-anchor`, **PROPOSED 2026-12-12**, doc 93 section 9: path and title only, at most 5, first in the section), plus one drift sentence when the last messages share no word with them; none for any other GC | current only; kept ahead of the other task-state items |
| Vault | wiki-linked docs for the task | by link and search, capped |
| GC backread | trigger thread in full at its current `gc_message_version`; other GCs summarised; each message followed by an `attached:` line when it carries references (**PROPOSED 2026-12-13**, doc 01 "Agent wake context": card, PR, Vault doc, file name and type, never file bytes) | never skip the trigger |
| Inbox | what woke the agent; reader hand-overs | verbatim; hand-overs carry validated fields only |

Section budgets are settings (`runtime.budget.*`). The manifest stores ids, version ids and hashes, not text, so a turn is reproducible.

### Session key [PROPOSED]
15's `session_taint` is keyed by `session_id`, defined here. A session is the unit of taint and holds the turns for one task. Each turn carries a `session_id`:
- Turns for one task share a session. Compaction keeps taint (15).
- A subagent child inherits its parent's `session_id`, so taint propagates down.
- A reader turn runs in its own session. The actor turn that receives its hand-over starts a fresh session that sees only the validated fields and owner or system content (15).

Interim (DECISIONS-LOG round 24, #442): the wake loop starts a new session per wake (`src/Bazaar.Server.Agents/Scheduling/InboxAgentScheduler.cs`), so taint does not yet carry across the turns of one task.

### Tool dispatch
`ToolDispatcher` (15) evaluates agent, session taint, tool, arguments and rate state, and returns Allow, RequireApproval or Deny. Credentials are injected host-side from `ISecretStore`; the model never sees secrets or host paths. VM calls go through 16's guest channel. Under hard taint, Tier 2+ calls require approval; soft taint alone does not gate. Each call is logged with arguments hash, exit code and duration. Per-call usage goes to `gw_usage` (05, C33), not `turn_step`.

**Registering a tool (built).** A component adds three things for each tool: a `ToolRegistration` (the runnable tool under its model name), a `ToolCapability` (its policy entry; a tool without one is denied) and a `ModelToolDefinition` (name, description and JSON schema for its arguments). `ToolCatalogue` collects the definitions at start, ordered by name, and refuses one with no registered tool, a repeated name or a schema that is not an object schema. A turn is offered only the catalogue entries its allowlist names, and a reader turn is offered none. Tools are offered per agent: a woken turn is offered only the catalogue entries that the agent's own grants name (`agent_tool_grant`, migration `agent_turns/0002`). Grants are set when the agent is created and changed only through a Tier 2 approval (doc 07). An agent with no grant gets no tool. **Default grants (PROPOSED, coordinator 2026-11-30, owner pending):** the operator setting `Bazaar:Agents:DefaultToolGrants` lists tools given to an agent that has no grant row at all, at creation or within a minute after. The shipped default is read-only: `ryusei.list`, `github.pr_read`, `memory_retrieve`, `kanban.list_mine` (added 2026-12-12, doc 12 "Own open cards"). An empty list switches defaults off. A revoked row counts as a row, so a default never undoes a revoke. Writes stay a Tier 2 approval (doc 07). The wake loop holds no operator-wide tool list and no route: each woken turn takes its route from the agent's model policy (`agent_model_policy.default_route`, doc 05).

### Subagents [PROPOSED]
A subagent is a child turn loop with fresh context, a tool allowlist that is a subset of the parent's, and a model from the parent's whitelist (05 deny-by-default). Its model follows `runtime.subagent_model_rule`. Limits, owned here (C36), are settings: depth (`runtime.subagent_max_depth`, default 2), concurrent children (`runtime.subagent_max_concurrent`, default 3) and a step ceiling per child (`runtime.subagent_step_cap`, default 40). Coding subagents in 17 use depth 1 inside this limit. Children do not post to a GC unless `runtime.subagent_may_post` is on (default off). The child returns a summary and a trace id; the full trace is stored for the parent and reviewers.

**Running-turn registry [PROPOSED, 2026-11-18].** A parent that spawns a subagent through a host adapter (the coding harness, doc 17) is identified only by its turn id, and nothing records what a running turn holds. The runtime keeps a registry of running turns: `IRunningTurnRegistry.TryGet(turnId)` returns a read-only `RunningTurnInfo` (agent id, session id, lease holder, tool allowlist, depth, step cap, trigger GC id and sequence, and the route). The turn runner registers a turn when its lease starts and removes it when the turn ends for any reason, including a crash and a lost lease; an entry never outlives its lease. The registry is in-process and read-only to callers, holds no message text, and a miss means "not a running turn", so a subagent request for an unknown parent is rejected, never defaulted. It lives in `Bazaar.Server.Agents.Abstractions` (interface and record) with the implementation in the Agents module; the Host adapter `IRuntimeSubagentParentDirectory` (doc 17) reads it. Built after the Agents extraction (#748) merges. **Restart [PROPOSED, 2026-11-30].** The registry is intentionally process-local and has no durable form: a restart ends every lease, so there is nothing to recover, and the next start begins empty. The lease and turn rows in Postgres are the durable record. The NoFakeInProduction guard lists `InProcessRunningTurnRegistry` in its process baseline with this reason; the line is not to be removed by building a table.

### Loop guards and scheduling [PROPOSED]
Scheduling of agent wakes (timers, intervals, watchers and one-shot events, the self-reinvoke model) is owned by RyuseiFuda (38). Its trigger fires enter this doc's inbox as the `ryusei_*` wake kinds, and its trigger limits sit beside the guards below. Inbox dedupe key [RESOLVED, doc 38 conflict 1]: `(agent_id, source_key, kind)`, where `source_key` is the GC line's `gc_seq` when the wake comes from a GC line, or the RyuseiFuda `fire_id` when it comes from a ticket. Counters are server-side and keyed by thread. On a trip the runtime stops waking the agents involved, posts a system notice in the GC, and admits them to the Psych Ward (26). Trips are logged to `guard_event`. Implementation of the agent post path: `GcAgentPostSink` hands a trip to `ILoopTripHandler` (`Bazaar.LoopGuard.Abstractions`; `Bazaar.Server.LoopGuard`), which writes the `guard_event` row, appends one idempotent system notice (`loop_guard_tripped`) and calls `IPsychWardGate`, each step independent of the others; the post is then refused. `IPsychWardGate` defaults to a no-op until the Psych Ward (26) is built. An optional `ILoopTripObserver` (PROPOSED, owner pending) lets another module learn of a handled trip without being part of it; the Issue Filer's loop-guard source (doc 70 section 10.5) is the first. Observers run last, each independent, and never change the outcome. Mention depth and the wake-stop are described below. Limits are settings; loosening one needs owner approval. **A person's message resets the thread [PROPOSED, 2026-12-10, built].** The guard counts agent messages and ping-pong "since a human message", so something must tell it when a person posts. `IGcHumanMessageObserver` (`Bazaar.GC.Abstractions`, namespace `Bazaar.Server.Gc.Mentions`) is called by the `gc.send` handler after a message from the owner or a human member is committed and before its mention rows are written; the runtime registers `LoopGuardHumanMessageObserver`, which feeds the guard a `HumanMessage` for that GC. An observer that throws never fails the send. Before this was wired nothing sent `HumanMessage`, so the count of agent messages in a GC only climbed: after `runtime.guard.thread_agent_messages` agent posts (default 20) every agent post in that GC was refused until the process restarted, however many people wrote in between. **The guard is fed tool calls, tool results, mention depth and wake trips [PROPOSED, 2026-12-12, built, owner pending].** (1) *Tool calls.* The tool dispatcher reports each call that policy allowed to the guard as a `ToolCall` (fingerprint of tool name and final arguments, after any hook narrowing) just before it runs. When the same call repeats past `runtime.guard.repeat_tool_call` in a row for one agent, the call is not run: the dispatch is `Denied` with reason `loop_guard:repeat_tool_call`, and the trip is recorded like a post trip (`guard_event`, one `loop_guard_tripped` notice in the turn's trigger GC, Psych Ward admission). A turn with no trigger GC records the trip with no GC (rule 4). a different call restarts it. (2) *Tool results.* After a tool ran in a turn with a trigger GC, the dispatcher reports a `ToolResult` for that GC, which clears the ping-pong run (not the agent-message count). (3) *Mention depth.* `GcMessage` has no parent, so the post sink keeps a bounded, process-local ledger of the depth of the posts it wrote (`MentionDepthLedger`, 4,096 entries). A post that mentions someone other than its author is one hop deeper than the line that woke the turn (`IAgentPostSink.PostAsync` now also takes the wake's trigger GC and sequence); a line not in the ledger, such as a person's, counts as depth 0, so the first agent mention is depth 1; a post with no mention ends the chain at depth 0. A restart forgets the chains, which can only loosen the guard. Mentions are read (never written) before the guard is asked, because the depth needs them. (4) *Wake trips post in the agent's last GC (owner, 2026-12-12).* A trip found by the wake check (`wakes_per_hour`) still holds the agent for the guard back-off, and is also handed to `ILoopTripHandler`. Its GC is the one the agent was last woken in (`IAgentLastGcSource`: the agent's newest inbox item that came from a GC line), so `guard_event` carries that GC, one `loop_guard_tripped` notice is posted there and `IPsychWardGate` admits the agent. An agent never woken by a GC line has no GC: `LoopTrip.NoGc` (the empty GUID), a `guard_event` row with a null `gc_id`, no notice. Each trip after the back-off is a new row. Proven on the real host by `tests/Bazaar.EndToEnd.Tests/LoopGuardFeedTests.cs`.
| Guard | Setting (default) |
|---|---|
| Ping-pong: two agents alternate N messages with no human or tool result between | `runtime.guard.pingpong_limit` (6) |
| Nested @mention chain depth | `runtime.guard.mention_depth` (4) |
| Wakes per agent per hour, all reasons including Skimmer-promoted | `runtime.guard.wakes_per_hour` (30) |
| Agent messages in a thread without a human message | `runtime.guard.thread_agent_messages` (20) |
| Identical tool call repeated | `runtime.guard.repeat_tool_call` (3) |

### Wake loop default (overnight plan item 41)
The wake loop is **on by default**, so a fresh company wakes agents on a card (a RyuseiFuda fire, doc 38) or a mention (a GC mention row) with no flag flipped. The setting is `Bazaar:AgentTurns:Scheduler:Enabled` (default `true`); an operator sets it to `false` to switch wakes off, and the host logs one line at start that says which. The default-on path is guarded: **Failed-turn backoff (PROPOSED, coordinator 2026-11-30, owner pending):** a turn that ends in a gateway failure holds its agent before the next wake: `FailedTurnBackoff` (default 10 s) doubling with each failure in a row, up to `FailedTurnBackoffMax` (default 10 min), spread by `FailedTurnBackoffJitter` (default 0.2); any other end resets it; zero switches it off. All three are keys under `Bazaar:AgentTurns:Scheduler`, in memory like the guard hold. Without it a down provider was asked every 2 s pass.
**Slow turns and crashed turns [PROPOSED, 2026-12-10, found by the whole-install soak (doc 34), owner pending].** Three rules, each from a failure the soak showed on a clean managed install. (1) *One slow turn holds only its own agent.* The wake loop may start a pass while an earlier pass still has a turn running; passes share one limit of `MaxConcurrentTurns` running turns, and an agent that already has a turn in flight is skipped by every later pass (it counts as a held lease). Before this rule a pass returned only after its slowest turn ended, so one model call that took two minutes stopped every other agent's wake for two minutes (mention latency 88 to 111 s against 1 to 2 s). The number of passes in flight is capped at `MaxConcurrentTurns`; a tick with the cap reached starts no pass. (2) *An expired lease is recovered by whoever takes it.* Taking an expired `agent_lease` row first runs the doc 06 recovery for the previous holder in the same transaction (abandon its running turns, mark its unfinished steps, return its claimed inbox items to pending), exactly what the `agent.lease_recovery` job does for a row it finds. Before this rule a new wake took the expired row first, so the dead holder's turn stayed `running` and its claimed item stayed `claimed` for good: a mention or an assignment that was in flight when the host stopped was never answered. (3) *The lease is kept alive while a step runs.* The runner renews the lease from a heartbeat every third of `LeaseSeconds` for as long as the turn is alive, in addition to the renewal before each step. The lease then only bounds how quickly a dead holder is noticed; it no longer has to outlast the longest model or tool call, so a local model that takes three minutes for one call no longer loses its turn (PR 2677 raised the lease to 20 minutes by hand for that reason). A heartbeat that finds the lease taken ends the turn as `LeaseLost` at once. `Bazaar:Turns:LeaseSeconds` keeps its meaning as the crash-detection time.
- **Kill switch first.** Before every wake the loop asks `IAgentWakeGate`; `Bazaar.Server.AgentSafety` answers from the kill switch (doc 15): a global stop or an agent stop denies the wake, the agent keeps its inbox items, and the guard is not asked, so a stopped agent adds nothing to its counters. With no kill switch composed, the gate denies every wake (fail closed).
- **Loop guard always on.** The guard is asked before every wake (chain depth, ping-pong, wakes per hour); a trip goes to the Psych Ward as above. No setting turns the guard off, and every limit is validated to be at least 1 (`LoopGuardOptions.Validate`), so no value disables it. Loosening a limit still needs owner approval.
- **Quota and spend limits still apply.** Each turn goes through the model gateway (doc 05) and the token budgets (doc 15); `RateLimited` or `SpendCapped` moves the agent to Resting.
- **Token quota in the turn loop [PROPOSED, 2026-12-10, built in the D2 slice].** The per-agent token quota of doc 48 section 11 (hour, day and week windows; tokens, never money) bites in two places, both owned by `Bazaar.Server.AgentSafety` and both failing closed when the spend cannot be read. (1) The turn runner asks `ITurnTokenBudget` (`Bazaar.Server.Agents.Abstractions`) before every new step, a model call or a tool call, and books the tokens each completed model call reported (a response replayed from an earlier run of the same turn is not booked twice). A denial ends the turn as `TurnEndReason.TokenBudget`: nothing further is sent, the inbox items are released, and the log names the window. A booking is allowed to take a window over its limit, because the call has already happened and the window must show it; so a quota can be overshot by at most one model call, and the next check denies. A final answer to a call already paid for is delivered. (2) The wake loop asks `TokenBudgetWakeGate` (an `IAsyncAgentWakeGate`) and does not wake an agent whose quota is used up; its inbox items stay pending and the first pass after a window has room wakes it. Without this gate the loop would start a turn that the runner stops at once, release the items, and repeat on every pass. A breach found by a turn's check is reported to the Psych Ward as a `token_hard_stop` (doc 26); the wake gate reports nothing and records nothing. With no database the budget denies and names no window (doc 15, "Safety stores without a database"). The limits are `Bazaar:Safety:Budgets:HourlyTokens`, `DailyTokens` and `WeeklyTokens` (provisional defaults, doc 48 OPEN 11.1). Not built: a notice in the GC when a mention goes unanswered for quota; a company-wide token quota (doc 43 mentions a daily cap per company for diagnosis only, and no other doc defines one: owner question); the agent's chip showing the stop.
- **Stays idle rather than failing.** If the setting was left at its default and the host cannot run turns (no model gateway, turn runner or loop guard), the loop logs why and wakes nothing; the host still starts. Setting `Enabled=true` explicitly keeps the older rule: the host stops at start with an error naming what is missing.
- **Tests** use fake agents (a fake turn runner and inbox reader, the real loop guard, no network): a mention wakes an agent once, a two-agent loop is stopped by the guard, the kill switch stops wakes, the setting off disables wakes, and a fresh configuration has the loop on.

### Thinking GCs
Each agent has a Thinking GC nested under each GC it works in (01; C11). Per-turn reasoning is posted as steps. The owner always reads; peers read on request; thinking is never injected into another agent's context. Vote reasoning is withheld until the tally is revealed. 25 and 26 do not publish Thinking GC text.

### Concurrency and recovery
One active turn per agent, via `agent_lease` (expiry and heartbeat). Mentions arriving mid-turn queue; interrupts are checked at tool boundaries. 05's quota state gates model calls: `RateLimited` or `SpendCapped` moves agents to Resting rather than failing turns. Each step is a row written before the next action. On restart the expired lease is recovered: completed tool results are reused; an in-flight model call is re-issued; an in-flight tool call is re-issued only if marked idempotent, otherwise recorded as `unknown` and the model is told. Nothing relies on shutdown hooks. Personal data in `turn_step` payloads is stored as per-person encrypted payloads (C01). Body retention is a setting (`runtime.turn_body_retention_days`, needs counsel).

**Stateless-resume conformance [PROPOSED, 2026-12-09, owner acceptance pending; vendor study brief B5].** The turn runner holds no durable state. `wake(session)` reloads the `turn_step` rows and resumes after the last completed step, so a new runner process can continue any turn a dead one was running. Subagent transcripts live under a sub-key with cascade delete, and every transcript entry is idempotent by entry id. A shared conformance kit (`Bazaar.Testing.Kit`, doc 78) states this contract as tests that every transcript store must pass; it runs against the Postgres store and an in-memory store. Acceptance: kill the runner at every step boundary under fault injection; a fresh runner reaches an identical final transcript and repeats no completed non-idempotent tool call. A task whose turn cannot be resumed closes with a task notice whose reason is `unfinished_at_resume`. This restates and tests the recovery rules above; it does not change them.

### Base choice [PROPOSED]
Start with a plain `BackgroundService` plus Postgres inbox and lease (`FOR UPDATE SKIP LOCKED`), behind `IAgentScheduler` so Orleans can replace it. Adopt Orleans only if it removes lease and recovery code without storing state outside Postgres or losing on idle memory and Windows hosting. Microsoft Agent Framework is cherry-picked for libraries only; its speaker-selecting orchestration conflicts with the no-orchestrator rule.

## Settings
Proposed rows for the doc 03 settings registry. Keys are dotted and prefixed `runtime.` for this area. Scope is install unless noted.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `runtime.activation_owner_review_count` | int | 3 [PROPOSED: the recommended default gave no number] | install | operator | no |
| `runtime.digest_interval_work_hours` | number | 2 | install | operator | no |
| `runtime.digest_at_shift_start` | bool | true | install | operator | no |
| `runtime.budget.system_tokens` | int | 4000 (Haiku-class) | agent | operator; owner per agent | no |
| `runtime.budget.memory_tokens` | int | 4000 | agent | operator; owner per agent | no |
| `runtime.budget.task_tokens` | int | 2000 | agent | operator; owner per agent | no |
| `runtime.budget.vault_tokens` | int | 4000 | agent | operator; owner per agent | no |
| `runtime.budget.backread_tokens` | int | 12000 | agent | operator; owner per agent | no |
| `runtime.budget.sonnet_multiplier` | number | 2 | install | operator | no |
| `runtime.guard.pingpong_limit` | int | 6 | install | operator | yes if loosened (owner) |
| `runtime.guard.mention_depth` | int | 4 | install | operator | yes if loosened (owner) |
| `runtime.guard.wakes_per_hour` | int | 30 | install | operator | yes if loosened (owner) |
| `runtime.guard.thread_agent_messages` | int | 20 | install | operator | yes if loosened (owner) |
| `runtime.guard.repeat_tool_call` | int | 3 | install | operator | yes if loosened (owner) |
| `runtime.skimmer_wakes_per_hour` | int | 20 (must not exceed `runtime.guard.wakes_per_hour`) | install | operator | no |
| `runtime.turn_step_cap` | int | 40 | install | operator | no |
| `Bazaar:Turns:LeaseSeconds` (host configuration, read at start) [PROPOSED, 2026-12-09, owner pending] | int (seconds) | 120, at least 5 | install | operator | no. [PROPOSED, 2026-12-12] A heartbeat renews the lease every third of this value while a step runs (see "Slow turns and crashed turns"), so it only bounds how quickly a dead holder is noticed and need not outlast the longest model or tool call |
| `Bazaar:RecoveryHook:SweepInterval` (host configuration) [PROPOSED, 2026-12-09, owner pending] | duration, whole seconds | 30 s, at least 5 s | install | operator | no. How often the `agent.lease_recovery` job recovers leases that expire after the startup sweep |
| `runtime.turn_post_max_bytes` | int (UTF-8 bytes) | 65536 [PROPOSED: the 64 KiB default came from the chaos-fix bundle (#872 B16), not from a DECIDED item; owner to confirm] | install | operator | no; a value above the shipped default needs owner approval |
| `runtime.subagent_max_depth` | int | 2 | install | operator | no |
| `runtime.subagent_max_concurrent` | int | 3 | install | operator | no |
| `runtime.subagent_step_cap` | int | 40 | install | operator | no |
| `runtime.subagent_may_post` | bool | false | install | operator | yes if enabled (owner) |
| `runtime.subagent_model_rule` | enum: `cheapest_allowed` / `parent_model` | `cheapest_allowed` | install | operator | no; always inside the parent's whitelist |
| `runtime.turn_body_retention_days` | int | 90 [needs counsel; the protective direction is shorter; upper bound is the C01 erasure window in 33] | install | operator | yes (owner) |

A turn's final reply longer than `runtime.turn_post_max_bytes` is refused: it is not posted to the GC, and nothing is truncated. The turn ends with reason `post_refused`.

The settings are stored in Postgres and audited on change (03, 15 `audit_log`). The setup wizard and advanced settings (27, 32) show them.

## Data and interfaces
```sql
agent(id, name, soul_version_id, state, model_policy_id, created_at)  -- soul_version_id names no table; the Soul an agent runs under is `soul_agent_binding` (07, ISoulBindings). policy -> 05; schedule and timezone -> 09 (agent_schedule)
inbox_item(id, agent_id, kind, gc_id, gc_seq, priority, state, due_at, claimed_by, claimed_at,
  unique(agent_id, gc_id, gc_seq, kind))  -- kind = a wake reason above; digest kind is gc_digest (13); 09, 12, 13, 24 add kinds only
turn(id, agent_id, session_id, role /*actor|reader*/, parent_turn_id, depth, wake_reason, status, started_at, ended_at, context_manifest jsonb)
turn_step(turn_id, n, kind /*model|tool|post|memory*/, request_hash, response jsonb, idempotent bool)
agent_lease(agent_id, holder, expires_at)
guard_event(id, gc_id, kind, counters jsonb, created_at)
```
```csharp
interface IAgentScheduler { Task WakeAsync(AgentId id, WakeReason r, CancellationToken ct); }
interface IContextAssembler { Task<ContextPlan> BuildAsync(Turn t, TokenBudget b, CancellationToken ct); }
interface IToolDispatcher { Task<ToolResult> InvokeAsync(Turn t, ToolCall c, CancellationToken ct); }
interface ILoopGuard { GuardVerdict Check(GcMessage m, ThreadStats s); }
// Interrupts: 24's PushAsync/PopAsync. No flat Interrupt method.
```
Contracts: the runtime calls GC `AppendMessage` and reads the current `gc_message_version` by `(gc_id, seq)` (01). It calls 05 with `(agentId, request)` and receives `ModelEvent`s, usage and `RateLimited(until)`/`SpendCapped`. It calls 08 `Search` and `Propose`; writes are validated server-side and land through VaultWriter. It emits `TurnStarted`, `TurnEnded` and `GuardTripped` to 23.

## Behaviour and edge cases
- Evidence on multi-agent cost and coordination is mixed (Anthropic reports about 15x tokens for multi-agent work; debate studies show more rounds can hurt). Guards and metrics are not optional.
- External content arrives by polling; the home host opens no inbound connections (C30).
- Edited messages: context uses the current version; the manifest records the version id seen.
- An agent's claim of "done" never counts; the server runs clean builds and tests (C37).
- Cost is a per-turn chip, never a gate (Question 2). A cost gate would revive the REJECTED Resource Economy.

## Testing
Fake gateway (scripted, cassette replay keyed by request hash, injected 429, spend cap, timeout, malformed tool calls), fake clock, injectable ids, real Postgres for inbox, lease and recovery. Key cases: a mention wakes exactly one turn; an unmentioned message reaches only the digest unless promoted, and promotion never drops; a ping-pong trip admits the agents to the Psych Ward; a kill between steps resumes without repeating a completed tool; a non-idempotent in-flight tool is marked `unknown`; two simultaneous mentions give one active turn; a duplicate inbox enqueue is a no-op; interrupt push and pop at depth 2; an actor turn's context never contains raw external text; hard taint blocks Tier 2 and soft taint does not; vote reasoning is absent from Thinking GCs before reveal; replay reproduces the same steps. LLM-judge evals run nightly and do not gate.

## Work packages
1. Schema and repositories: agent, inbox_item, turn, turn_step, agent_lease (04 conventions).
2. Inbox and wake service: priorities, digest batching (1).
3. Lease and crash-recovery job (1).
4. Context assembler with budgets and manifest (1; 08 and 01 read APIs).
5. Turn loop and step persistence over the 05 seam with a fake (1, 3).
6. Tool dispatcher integration: grants, taint gate, logging (5; 15).
7. Loop guards, `guard_event`, Psych Ward admission (2; 26).
8. Subagent runner with depth and tool limits (5, 6).
9. Thinking GC writer and visibility rules (5; 01).
10. Record and replay harness, scenario tests (5; 34).
11. Orleans spike behind `IAgentScheduler` (2, 3).
12. Pilot metrics: vote flips, guard trips per 100 threads, tokens per outcome, fake-success rate, Skimmer miss rate (5, 7).

**Implementation status note (2026-12-09, PROPOSED).** WP12 is built as a read-only module, `Bazaar.Server.PilotMetrics` (+ `.Abstractions`, `.Postgres`), with an owner-only `POST /company/pilot-metrics` report. The coordinator relayed on 2026-12-09 that the owner favours these definitions on a decision card (a thread is a GC thread, an outcome is an `owner_accept` event, "guardrails flat" means within 5%); they stay PROPOSED until the owner confirms in the docs. Definitions the docs left open, proposed here: a "thread" is a GC with owner, human or agent activity in the window; an "outcome" is a PR with an `owner_accept` outcome event (no persisted merged-PR fact exists yet); fake-success rate is flagged check runs over all check runs; a Skimmer miss is a should-wake label on a deferred decision. A metric with no source reports `Unavailable` with a reason, never zero. Update 2026-12-09 (PROPOSED): outcomes and merged-PR facts now come from the outcome ledger read side (doc 11) and the GitHub merged-PR facts (doc 21).

## Conflicts
- 07 lists Soul states active, paused and retired; this doc's lifecycle replaces them (C04).
- 09 still defines a 15-minute break and "mandatory walk" (C34), its own `inbox_item` and schedule tables (C04), and an owner override that must use 24's `emergency` tag (C35).
- 13 has a 30-minute digest, its own `digest_items` table and a 20-per-hour scored-wake cap; all must move to this doc's inbox and cadence and 15's shared cap table (C08, C36). 13 also cites this doc's question numbers ("Q4"); they now point to Settings.
- 26 cites this doc's "Q14" for the Lucky wake; it now uses the Brainstorm reason and the Settings table.
- 17 gives runtime subagents depth 1 and a Haiku default; subagent limits are owned here (C36). 17 must cite the setting keys.
- 05 and 04 must use the C04 names (`agent_model_policy`, `quota_state`); 04's `agent_model_allow` is dropped.
- 15 must define the reader hand-over schema, the shared quota table (C36) and the session role used here as `turn.role`.
- 24 must define the `PushAsync`/`PopAsync` contract (C35).
- 01 must use the `gc_event`/`gc_message`/`gc_message_version` names and the 15 trust enum (C09, C20).
- 08 must be redrafted to Vault-backed memory (C38).
- 16 names the guest interface `IGuestChannel`; 17 names `IWorkspace`. They must be one interface.

## Questions for the owner
1. Base: approve the plain hosted service behind `IAgentScheduler`, with the Orleans spike and criteria above?
2. Cost as a per-turn chip only, with stops only from quotas and guards? Default: yes. Stays a question because a cost gate would reopen the REJECTED Resource Economy.
3. Confirm the reader/actor split as the v1 mechanism for external input (C18, Claude's reading). Default: yes, starting with email triage.

MOVED TO SETTINGS: runtime.activation_owner_review_count, runtime.digest_interval_work_hours, runtime.budget.system_tokens, runtime.budget.memory_tokens, runtime.budget.task_tokens, runtime.budget.vault_tokens, runtime.budget.backread_tokens, runtime.budget.sonnet_multiplier, runtime.guard.pingpong_limit, runtime.guard.mention_depth, runtime.guard.wakes_per_hour, runtime.guard.thread_agent_messages, runtime.guard.repeat_tool_call, runtime.skimmer_wakes_per_hour, runtime.subagent_max_depth, runtime.subagent_max_concurrent, runtime.subagent_step_cap, runtime.subagent_may_post, runtime.subagent_model_rule, runtime.turn_body_retention_days (DECISIONS-LOG round 13)

ANSWERED: only Skimmer promotion wakes an agent for an unmentioned message (DECISIONS-LOG round 3, C08).
ANSWERED: no "mandatory walk"; a loop-guard trip admits the agents to the Psych Ward (round 9, C34).
ANSWERED: Thinking GC visibility and withheld vote reasoning (round 3, C11).
ANSWERED: interrupts use 24's stack; vacation bypass needs the `emergency` tag (round 9, C35).
