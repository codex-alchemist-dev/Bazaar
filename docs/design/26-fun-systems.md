# Fun and Social Systems

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 5
Depends on: 01-gc-data-model.md, 02-wire-protocol-and-sync.md, 03-server-host-and-providers.md, 04-postgres-schema-and-migrations.md, 06-agent-runtime.md, 07-soul-system.md, 08-memory-system.md, 09-work-life-simulation.md, 11-reputation-and-peer-review.md, 12-kanban-and-dependencies.md, 13-skimmer-bouncer.md, 14-identity-service-and-passport.md, 15-security-taint-and-approvals.md, 16-agent-vms-and-environments.md, 17-coding-agent-harness.md, 18-vault.md, 20-engine-integration-api.md, 33-backup-dr-and-export.md, 36-community-and-external-platforms.md · Used by: 27-client-architecture.md, 28-windows-client.md, 29-android-client.md, 34-testing-strategy.md, 36-community-and-external-platforms.md

## Purpose
The creative and social systems that make the company feel like a team: recovery for agents that spiral, reflection after failure, decision comparison, history replay, an owner-preference filter, a timed brainstorm, game playtesting and the casual GC. Each changes real state or leaves real records, and none may leak private data.

## Decided inputs
- v1 scope: Psych Ward and vent post, What If and Time Machine, Mirror Agent, Lucky mode, Playtest (Bazaar.md section 4, owner 2026-10-24).
- Sidewalk is the casual, non-code GC; the name stays (Bazaar.md section 2).
- GCs are append-only; edits keep every version in `gc_message_version` (01, 04; round 1, C09). GC types are rows in a registry (round 6, C19). Events serve GCs, never replace them (CLAUDE.md).
- Personal fields are per-person encrypted payloads; erasure destroys the key and appends a tombstone (round 2, C01). Legal sufficiency needs counsel.
- External content taints a session hard; agent text taints softly, only from a tainted source session; Tier 2 actions gate on hard taint (round 2, C06). Reader sessions read untrusted input and hand over summaries (round 6, C18; Claude's reading, owner to confirm).
- Approval tiers follow 15's ladder with 36's stricter community defaults (round 7, C21).
- Wake reasons are owned by 06; the Skimmer may promote a digest item early under a cap (round 3, C08). Any loop-guard trip admits the agents involved to the Psych Ward, with no separate break (round 9, C34).
- Thinking GCs nest under each working GC; never injected into another agent's context; vote reasoning hidden until the reveal (round 3, C11).
- Memory and other written artifacts live in the Vault; Postgres holds the GC log, structured state and indexes (round 11, C38).
- Git pushes run host-side; tokens never enter a VM (round 2, C05). Sandbox and persona roles are profiles on the two per-agent VM images (round 7, C22).
- Presence uses eight labels plus overlays (round 11, C43). Roblox Studio runs only on Bazaar.Windows (Bazaar.Soul.md section 2).
- Configurability rule (round 13): plain values and policy choices are settings with safe defaults; they may tighten a floor, never loosen it.

## Design

### 0. Rules for every fun system [PROPOSED]
1. Output is a GC entry, a derived view with citations, or a sandbox artifact. No hidden channel.
2. Only owner-approved outcome events reach the reputation ledger. Ward, vent, Sidewalk, Lucky, What If and playtest notes weigh 0 by default (see `what_if.reputation_weight`).
3. Text leaving a private scope (vent, Mirror, playtest notes) passes the sanitizer and a posting tier. Never published: DM and Thinking GC text, Passport and credentials, the owner preference profile, quarantined or T0/T1 memory (08 tiers), screen content outside a captured game window.
4. Fun activity follows the agent's schedule and quotas (09). Wakes follow 06 and 13, unless a rule below names a wake reason.
5. **Client UX (high level):** ward chip and owner-only ward count on the Windows start screen; vent drafts in "awaiting you" only when publication is requested; replay scrubber in the GC view; Mirror annotations beside suggestions, original shown; Lucky as a timed banner; playtest recorder in Bazaar.Windows; Sidewalk as an ordinary GC with a digest.

### 1. Psych Ward (The Asylum) [PROPOSED]
Purpose: a real recovery state for agents that repeatedly fail or spiral. It changes availability, session and permissions.
- **Triggers** (deterministic first): loop-guard trip (06); three consecutive failed outcomes on one tag (11); denied-call or canary anomaly (15); token hard stop (15 shared limits); self-referral; owner referral. A classifier hit alone never admits.
- **RyuseiFuda [PROPOSED, doc 38]:** trigger ping-pong and chain-depth trips use this same ward path (doc 38, loop limits table).
- **Admission:** opens a `ward` GC (registered type); Work-Life state becomes BREAK with overlay WARD (09); the session ends and a fresh one starts, seeded only with the check-in (15). Who may admit follows `ward.admission_mode`; the owner can always admit or discharge.
- **While admitted:** pushes, merges and public posts are refused (fixed, not a setting); the 09 cover takes the inbox.
- **Check-in:** a `checkin` entry: attempted, believed failing, needed, will not touch.
- **Discharge:** after the minimum stay (`ward.min_stay_minutes`) and review by whoever `ward.discharge_by` allows. The failure record stays.
- **Work-Life:** a curfew admission follows `ward.curfew_behaviour`. A loop-guard trip replaces the 09 "mandatory walk" and the 15-minute break; 09 and 06 drop their own definitions (C34).
- **Reputation and security:** no score. Check-in text is agent trust data (source_trust `agent`, 15) and grants nothing.

### 2. Vent post [PROPOSED]
Purpose: written reflection after a failure.
- **Trigger:** a card returned from Review, rejected by the owner, or reverted (12). When `vent.required_before_card` is on, a draft goes to the agent's private `vent` GC (type registered in 01) before it claims a new card. Keyed by failure reference, so restarts are idempotent.
- **Shape:** what happened (by GC seq reference, no quotes), what it would change, what it is unsure of.
- **Sanitizer:** strips names of people and agents, repo and customer names, Vault paths, quoted GC or external text, and secrets.
- **Publication:** private by default; publication is optional. Public publication is a separate Tier 2 action (15) to the target in `vent.publish_target`. The default target is the internal General Bazaar GC. An external target needs an operator-set target from 36 and counsel review (see the Settings table).
- **Taint and reputation:** a draft from a hard-tainted session is held for the owner. A draft from a softly tainted session is held only if its source session was tainted (C06). Vents are never scored.

**Implementation status (2026-11-22).** Triggers beyond the loop guard enter through `IWardTriggerIntake`: repeated failure (newest `ward.repeated_failure_count` outcomes on a tag all failed, default 3), canary use, denied calls at `ward.denied_call_threshold` (doc 15 gives no number, so it is an operator setting, shipped default 5, PROPOSED), token hard stop, self referral and owner referral. There is no entry for a classifier hit, so a classifier alone never admits. Callers pass the facts. Reputation's `OutcomeWardWatcher` reads the newest outcomes on a tag from the ledger (failed means x = 0) and hands the window to the intake; whatever records an outcome calls it. Agent safety reports token hard stops and repeated denials (window 10 minutes, PROPOSED); canary use is reported by agent safety's containment sink (freeze first, then the ward), and the runtime's self referral still needs a caller. The server side of sections 1 and 2 lives in `Bazaar.Server.PsychWard` (plus `.Abstractions`): admission, check-in, discharge, fixed restrictions, the owner overview, vent writing with the sanitizer, the card gate and the publish gate. It replaces the loop-guard module's no-op `IPsychWardGate`, so any loop-guard trip admits every agent involved. Stores are Postgres (`ward_stay`, `vent`, `vent_open_failure`, migration namespace `psych_ward`, one active stay per agent enforced by a partial unique index) with an in-memory fallback when no database is registered; vent rows hold only sanitized text, and per-person encryption (C01) waits for the cipher component. GC entries: each stay opens its own `ward` GC (owner and agent) with admitted, `checkin` and discharged entries; each agent has one private `vent` GC with written and published entries that carry references and status only, because the text waits for the cipher. They are `system` events with deterministic GC ids and event keys, so retries add nothing, and they are written only when the host registers the GC log, provisioner and principal directory. Work-Life: the availability machine (doc 09) has `WardAdmitted` (any state to BREAK with overlay WARD) and `WardDischarged` events, a ward agent is not woken by a schedule start, break end or owner emergency until the owner or reviewer discharges, and presence shows the `ward` overlay. `ward.curfew_behaviour` is a setting (`queue_next_shift` default, `admit_now`): a curfew admission counts from the agent's next shift start while restrictions apply at once. **OPEN (owner call, on the morning list):** should an owner emergency wake a ward agent? Today it does not and the owner discharges first. The owner for GC entries comes from the `human` table (the one active `owner`), until identity offers an owner lookup. `Bazaar.Server.OutcomeLedger` (with `.Abstractions`) records outcomes into the doc 11 ledger (`IOutcomeRecorder`, idempotent on the dedupe key, default weights from doc 11's table); after a new failed outcome (x = 0) the reputation module's `WardOutcomeListener` hands the ward the agent's newest outcomes on each tag. Still open: driving the overlay from the ward (no availability store exists yet), a schedule-backed curfew probe, and the other triggers beyond the loop guard.

### 3. What If Engine [PROPOSED]
Purpose: compare a decision with its alternatives using real runs.
- **Triggers:** owner request; a Council vote with named alternatives (10); an architecture card.
- **Flow:** fork at a decision seq. Each branch runs one task list scored on metrics fixed beforehand (CI result, diff size, review band, tokens). The metric spec is hashed first; a mismatch aborts.
- **Sandbox:** a `sandbox` GC linked by a `fork_link` row. No Passport and no GitHub App token; default-deny egress (16, 15). Pushes are host-side (C05) and land only on `sandbox/*` refs.
- **Work-Life:** BREAK and OFF windows by default, counted against quota.
- **GC:** the main GC gets one `system` entry. Reports state their limit: counterfactuals ignore other agents' and the owner's reactions.

### 4. Time Machine and Historical Replay [PROPOSED]
Purpose: read the company's history as it was, and fork from any point.
- **Replay is read-only.** A cursor `(gc, seq)` renders the GC to seq N: each message at its latest version at or below N (`gc_message_version`); Kanban state rebuilt from the task event log (12); the nearest Vault commit (18), which holds the memory then in effect; and the Soul and reputation versions then in effect (07, 11). The default view follows `replay.default_view`.
- **No re-execution.** Model output is not deterministic; re-driving a decision belongs to What If.
- **Fork:** `fork(gc, seq)` creates a new project GC linked to the source and to a Vault branch. No messages are copied by default (Q1).
- **Permissions:** the 01 viewer filter applies to every replayed entry; quarantined entries are not delivered to agents.

**No database, no memory fallback [PROPOSED] (owner decision 2026-12-06, decision card "Remove fallbacks", recorded in #2377; this section pending the owner's confirmation).** With no database `IForkLinkStore` is `UnavailableForkLinkStore`: a fork is refused before any fork GC is provisioned and listing is empty. Each stand-in reports a degraded part to health naming the missing database (BAZAAR-COMPONENTS.md section 4.3), the host still starts, and the in-memory class remains only as a test fake that tests register themselves.


### 5. Mirror Agent [PROPOSED]
Purpose: a server-side model of the owner's preferences, used to annotate, order and offer rewrites of agent suggestions in the owner's view.
- **Learns only from owner decisions:** card accept or reject with reason, owner edits to agent text, review comments, Council tie-breaks, explicit preference statements (the set is `mirror.signal_kinds`). No keystroke, clipboard, screen or file capture. Clients learn nothing; they display what the server returns.
- **Storage:** `mirror_signal` and versioned `mirror_profile` in Postgres (Q4), with encrypted payloads (C01). Owner-scope; excluded from the Soul export (07) and from Hive Mind (25).
- **Keys [PROPOSED]:** payloads and the profile body are sealed with AES-256-GCM under the owner's live `person_key` data key (doc 04), wrapped under the KEK through `IKekProvider`, with the row as associated data. The owner is the active `human` row with role `owner`. Erasure of the owner's keys makes Mirror unreadable. Sealing fails closed: no owner, no KEK or a destroyed key is an error, never plaintext.
- **Method:** counts plus retrieved examples; no fine-tuning. A rule applies only above `mirror.evidence_threshold`, shown with its count.
- **Output:** annotations, ranking in the owner's view, and an optional rewrite offered as a separate suggestion (`mirror.allow_rewrite_offers`). The original always stays visible; Mirror never removes an item (fixed). This keeps the owner's accept record in 11 unfiltered.
- **Gateway:** the profile enters a prompt only if `mirror.model_source` allows a hosted model. Never in agent prompts.
- **Owner controls:** view, edit or delete rules; pause learning; wipe profile and embeddings.

### 6. I'm Feeling Lucky [PROPOSED]
Purpose: a timed all-hands brainstorm for stuck or open problems.
- **Trigger:** owner only, with a prompt. The time box is `lucky.run_minutes`; runs per day are capped by `lucky.max_runs_per_day`.
- **Participants:** agents selected by `lucky.participation`. Each gets a recorded random persona seed. Opted-in agents are woken once at start by the 06 `brainstorm` wake reason, not by a 13 override (C08), and each is capped at `lucky.max_ideas` ideas.
- **Output:** an ephemeral `brainstorm` GC. Ideas are entries tagged `idea`, with source_trust `agent`. Reactions are not votes.
- **No execution:** an idea never becomes work. Under `lucky.cards_from_ideas`, the server creates Backlog cards (12) only for ideas the owner marked.
- **Security:** external text taints the session (C06); a secret-shaped string quarantines the idea.
- **Run storage [PROPOSED]:** one `lucky_run` row per run (component `lucky`, migration 0001), holding the prompt, time box, participants and ideas as JSON. The daily cap counts rows per owner per UTC day. Owner start is the `lucky.start` wire request, which stores the run and applies its plan. Owner-marked ideas become cards when the idea-recording path lands. Owner morning list.
- **Idea recording and marks [PROPOSED]:** an agent records an idea with `lucky.idea` under its own principal. The server checks the run, the per-agent limit and the sanitizer, then appends a kept idea to the brainstorm GC at once. The owner marks an idea with `lucky.mark`, which creates its Backlog card from that message. Re-marking returns the same card. Quarantined ideas count toward the limit and never reach the GC or a card.
- **Opt-in and candidates [PROPOSED]:** opt-in lives in Lucky's own `lucky_opt_in` table (default false), set by the owner with `lucky.opt_in`. The server builds the candidate list from the non-retired agents. "On shift" means active rather than resting, until the doc 09 schedule exists. The client sends no candidates.
- **Module layout [PROPOSED]:** the Lucky Postgres provider `Bazaar.Lucky.Postgres` (`LuckyPostgresComponent`, `AddBazaarLuckyPostgres`) holds the run store, opt-in store, candidate source and run sink (`PgLuckyRunSink`), and depends on the `Bazaar.Lucky` abstractions plus the GC, agents-inbox and contracts abstractions, never on `Bazaar.Server`. The card step goes through the optional `ILuckyCardWriter` port (in `Bazaar.Lucky.Abstractions`). The Kanban bridge `Bazaar.Lucky.Kanban` (`LuckyKanbanComponent`, `AddBazaarLuckyKanban`) binds that port to the Kanban task service. Without the bridge, or without a bound task service, owner marks make no cards; the run still applies and the other steps are unchanged (modules degrade, not fail).

### 7. Playtest Mode [PROPOSED]
Purpose: UX feedback from persona players, within what agents can perceive.
- **Tier A (autonomous):** Godot `--headless` scenarios with state assertions and Luau static checks (Bazaar.Soul.md section 2). Personas read state dumps, never pixels.
- **Tier B (human-assisted, Bazaar.Windows only):** the owner or a tester plays a build. The client records timestamped inputs and, at `playtest.capture_interval_seconds`, captures the game window only. Snapshots upload through the authenticated blob surface in 02 (C15). A tool-less reader session writes UX notes. Roblox Studio is Tier B only. Whether window capture is an allowed client-side exception is Q3.
- **Limits:** playtests never edit project files. Findings become Backlog cards only when the owner marks them. Persona scripts run in a no-secrets VM profile with egress denied (16, 17). Hosted vision is off unless `playtest.hosted_vision` is set.
- **Reputation:** notes weigh 0 until an owner-accepted card traces to them.

**Module ownership (2026-11-30).** One implementation per concept: the Psych Ward and vent post are `Bazaar.Server.PsychWard`, the Mirror Agent is `Bazaar.Server.Mirror`, Lucky is `Bazaar.Lucky`. `Bazaar.Server.Fun` (+`.Abstractions`) holds only Sidewalk settings; its earlier copies of the ward state machine, vent drafter and Mirror engine were retired because the real modules carry the same behaviour. `FunSeamOwnershipTests` fails if a second copy appears.

### 8. Sidewalk [name DECIDED; behaviour PROPOSED]
Purpose: the casual GC where social behaviour lives. The General Bazaar GC is the default Sidewalk.
- **Type** `sidewalk` (registered in 01): no Kanban binding, no task routing.
- **Wake:** mentions and owner messages wake. Other messages reach the digest; the Skimmer may promote one early under the 13 cap (C08). The daily token cap per agent is `sidewalk.daily_token_cap`, drawn from the 15 quota table.
- **Authority:** a Sidewalk message never creates a task, decision, approval or vote. Link unfurling is off; no reputation scoring from Sidewalk.

## Data and interfaces
This doc owns these tables (C16). Agent, turn and inbox tables are 06's; schedule and availability are 09's; shared quota limits are in 15's table (C36).
```sql
ward_stay(id, agent_id, trigger, state, admitted_seq, discharged_seq, reviewer_id)
vent(id, agent_id, failure_ref UNIQUE, draft_payload, sanitized_payload, status, publish_target, approved_by)
  -- payload columns are per-person encrypted (C01)
what_if_run(id, decision_ref, branch, metrics_spec_hash, status, result jsonb)
fork_link(new_gc_id, source_gc_id, source_seq, vault_commit)
mirror_signal(id, kind, source_ref, weight, payload, created_at)  -- payload encrypted
mirror_profile(version, rules jsonb, evidence_refs jsonb, created_at)  -- encrypted
playtest_run(id, engine, build_ref, mode, input_log_ref, snapshot_blob_refs jsonb)
```

### Settings [PROPOSED]
Registered in the doc 03 settings registry (round 13). Defaults are safe; operators change them in the setup wizard or advanced settings.

| Key | Type | Default | Scope (install/project/agent) | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `ward.min_stay_minutes` | int (minutes) | 60 | install | operator | Tier 2 (a lower floor loosens recovery) |
| `ward.admission_mode` | enum: automatic, owner_only | automatic | install | operator | Tier 2 |
| `ward.discharge_by` | enum: owner, owner_or_clean_reviewer | owner_or_clean_reviewer | install | operator | Tier 2 |
| `ward.curfew_behaviour` | enum: queue_next_shift, admit_now | queue_next_shift | install | operator | Tier 1 notice |
| `vent.required_before_card` | bool | true | install | operator | Tier 1 notice |
| `vent.publish_target` | enum: internal_general_gc, or an operator target from 36 | internal_general_gc | install | operator (needs counsel for external targets) | Tier 2 per post; target change Tier 2 |
| `what_if.reputation_weight` | decimal 0 to 1 | 0 | install | operator | Council may propose (rule 2 of section 0) |
| `replay.default_view` | enum: current, history | current | install, per-viewer override | any member (client preference) | none |
| `mirror.signal_kinds` | list | accept/reject, owner edits, review comments, Council tie-breaks, explicit statements | owner | owner | none |
| `mirror.evidence_threshold` | int | 5 | owner | owner | none |
| `mirror.allow_rewrite_offers` | bool | true | owner | owner | none |
| `mirror.model_source` | enum: local, operator_approved_hosted | local | install | operator (needs counsel for hosted) | Tier 2 |
| `lucky.run_minutes` | int (minutes) | 20 | install | operator | none |
| `lucky.max_ideas` | int per agent per run | 5 | install | operator | none |
| `lucky.max_runs_per_day` | int | 1 | install | operator | none |
| `lucky.participation` | enum: on_shift_or_opted_in, opted_in_only | on_shift_or_opted_in | install | operator | none |
| `lucky.cards_from_ideas` | enum: owner_marked, none | owner_marked | install | owner | none |
| `playtest.capture_interval_seconds` | int | 60 [PROPOSED] | install | owner | none |
| `playtest.hosted_vision` | bool | false | install | operator (needs counsel) | Tier 2 |
| `sidewalk.daily_token_cap` | int tokens per agent | the 15 quota-table value | install | operator | none |

Fixed, not settings: owner-only Lucky trigger, the Mirror rule that nothing is removed, host-side pushes, and the taint rules.

## Behaviour and edge cases
- **Erasure (C01):** vent drafts, Mirror signals and profile payloads, and playtest snapshot blobs are personal-data candidates. Erasure destroys the key and appends a tombstone; structure and timestamps stay. `fork_link` rows are metadata. Backup retention equals the erasure window (33). Counsel confirms legal sufficiency.
- **Vault material:** replayed memory and Vault commits are personal-data candidates inside Markdown and git history. That answer is open (18, 33).
- **Ward versus wake:** a ward admission removes Tier 2 capabilities and queues wakes; it does not drop inbox items (06).
- **Lucky cap:** the run-scoped wake ends when the time box (`lucky.run_minutes`) does.

## Testing
No real models or displays. Scripted fake gateway; real Postgres.
- Ward: trigger matrix; every loop-guard trip admits; admission removes Tier 2 capabilities; discharge follows `ward.discharge_by`.
- Sanitizer: golden corpus of planted names, emails, tokens and paths; zero leaks.
- Vent: hard-tainted draft held; soft-tainted draft held only with a tainted source; public path refused without approval. Erasure tombstone makes a vent draft unreadable.
- What If: changed metric spec aborts.
- Reader session: output validated against schema; untrusted text never reaches the actor session.
- Replay: rebuild-from-zero equals live state at N; DM hidden from non-members; fork writes no messages.
- Mirror: wipe removes profile and embeddings; annotate-only leaves the original item visible; rules below `mirror.evidence_threshold` do not apply.
- Lucky: recorded seed reproduces assignment; wake arrives through the 06 reason, not a 13 override; ideas beyond `lucky.max_ideas` are refused.
- Playtest Tier B: window-only capture; project hash unchanged. Avalonia.Headless for each UX surface in rule 5.

## Work packages
1. Sanitizer and golden corpus. No dependencies.
2. Ward state machine on the 09 BREAK state, with triggers. Depends on 09, 06.
3. Vent drafts and publish gate. Depends on 1, 15 tiers, 04 encryption key table.
4. Sandbox VM profile and What If runner. Depends on 16, 17.
5. Replay projector and `fork_link`. Depends on 01, 04, 18.
6. Mirror signals and profile (server only). Depends on 01, 11.
7. Lucky controller and the `brainstorm` wake reason. Depends on 06, 12, 13 (promotion cap only).
8. Playtest Tier A (headless, depends on 20) and Tier B (capture, depends on 02 blob surface and 28).
9. Sidewalk type defaults and wake rule (01, 13). Client views with Avalonia.Headless (27).

## Conflicts
Remaining only. Cross-doc fixes are listed for the owning doc.
1. **Vent target (36).** 36 must name the operator-set posting targets that `vent.publish_target` refers to.
2. **Reader-session primitive (15).** Playtest notes, Mirror, Lucky and Sidewalk rely on a tool-less reader session. 15 must define it and its hand-over format (C18).
3. **Presence labels (09).** 09 must adopt the eight labels and overlays (C43); WARD is an overlay.
4. **Erasure in Vault history (18, 33).** Memory and commits holding personal data cannot be erased by key destruction. Open (C38 consequence).
5. **Client capture (17, 28).** Playtest window capture is not in the ratified client-side exceptions (C17). See Q3.

### Module layout and gap decisions (PROPOSED, 2026-11-18)
Time Machine, Playtest and What If are separate module pairs (`Bazaar.Server.TimeMachine`, `Bazaar.Server.Playtest`, `Bazaar.Server.WhatIf`, each with `.Abstractions`), listed in doc 40. They reference other modules through abstractions only and never `Bazaar.Server`. Each owns a migration namespace (`time_machine`, `playtest`, `what_if`, derived from the component id); `fork_link` belongs to `timemachine`, `playtest_run` to `playtest`, `what_if_run` to `whatif`. Gaps the sections above leave, decided as the most robust option:
- **Replay frames are pure functions of the log.** A frame at `(gc, seq)` is computed from `gc_message_version` rows at or below `seq`; the projector keeps no mutable state, so rebuild-from-zero equals the live state at N by construction. Seq above the viewer's grant is clamped to the grant, never an error that reveals the head.
- **Fork links, not copies (Q1 default).** `fork_link` is append-only, and a fork request is idempotent on `(source_gc_id, source_seq, request_id)`.
- **Missing sources degrade.** If Kanban, Vault or Souls are not loaded, the frame carries that part as `unavailable`, not an error.
- **Playtest Tier A scenarios** are declared data (engine, build ref, scenario id, assertions); results are state dumps with a content hash. Personas never see pixels. The project hash is recorded before and after a run, and a change fails the run.
- **Playtest Tier A host binding (PROPOSED, 2026-12-09; owner name pending).** One module, `Bazaar.Server.Playtest.Host` (`playtest-host`, depends on `playtest`), binds the three fail-closed ports. It reaches the guest only through `IPlaytestGuestProvider` (in `Bazaar.Server.Playtest.Abstractions`): one sandbox guest per build ref, with an attested `HostProfile`. A provider adapter onto the VM module's sandbox profile (no secrets, egress denied, doc 16) is separate work; until one is registered the host reports `IPlaytestGuestProvider` as missing and every run ends `ProfileRejected`. Nothing runs on the server itself, because the server cannot promise no secrets and no egress.
  - **State dump protocol.** The guest runs `<engine binary> --headless --script <scenario dir>/<scenario id>.gd` (Godot) or `<luau binary> <scenario dir>/<scenario id>.luau` (Luau). Each stdout line `BAZAAR_STATE <key>=<value>` is one dump entry. A key outside `[A-Za-z0-9_.:/-]{1,128}`, a value over 4096 characters, a repeated key, a non-zero exit, or output over the cap fails the run as `HostFailed`; a timeout is `TimedOut`. Other output lines are ignored.
  - **Project hash.** SHA-256 over the guest project tree, sorted by relative path, each entry `path`, size and file SHA-256, skipping the ignore patterns (default `.git/`, `.godot/`, `.import/`, `*.tmp`). A tree over the file or byte cap is refused, not hashed partially.
  - **Notes.** The note is a deterministic report (status, assertions, state dump as inert fenced text, control characters stripped, size capped), not model prose; the reader-session prose step stays a later work package. It is written through `IVaultPageWriter` at `company/memory/playtest/<run id>.md` (an already allowed prefix), idempotent by run id, so a run leaves one note. Without the Vault writer the part reports `IVaultPageWriter` missing and the run still completes.
  - **Settings (all operator, safe defaults).** `playtest.host.godot_binary` (`godot`), `playtest.host.luau_binary` (`luau`), `playtest.host.scenario_dir` (`playtest/scenarios`), `playtest.host.project_root` (`/work/project`), `playtest.host.max_output_bytes` (1 MiB), `playtest.host.hash_ignore`, `playtest.host.max_hashed_files` (20000), `playtest.host.max_hashed_bytes` (512 MiB), `playtest.host.note_prefix` (`company/memory/playtest/`). Config section `Bazaar:Playtest:Host`.
- **Fork target (PROPOSED).** A fork creates one project GC (`type_key` project, no parent, no link metadata) with the requester as its only member, through the GC module's `IGcProvisioner`; the id is `DeterministicGcId` of the request id, so a retry lands in the same GC. The link lives only in `fork_link`. Members are not copied, because copying could leak a DM into a new room. The Vault branch comes from the Vault module's time-travel seam and is null when the Vault is not installed. A Host adapter (`GcForkTargetProvisioner`) binds the Time Machine's `IForkTargetProvisioner` to the GC seam, so GC never depends on Time Machine.
- **Replay view modes.** `current` opens live with no banner, and a read-only banner appears once the viewer scrubs back; `history` keeps the banner on at every seq, the head included. The per-viewer override is a client preference, kept behind the module's `IReplayPreferences` (in memory until the client has a durable preference store). Replayed message text is decoded by GC event kind, with a neutral placeholder for kinds the client does not know. The client pane model is `{gcId, headSeq, defaultView}`. The replay and fork wire messages need doc 02 before a real client transport exists.
- **Snapshot list (PROPOSED).** `IReplayPointLister` lists the points a frame can be rendered at, read-only, from the GC log through `IGcLogReader` (so grants and viewer filters are the reader's). One point per log event, or with a time bucket the last event of each bucket. For the owner only, audit entries from an optional `IReplayMarkerSource` (Time Machine ships `PostgresReplayMarkerSource`, which selects only `ts` and `kind` from `audit_log` and yields nothing when the table is absent; an audit module may register its own source instead) are placed at the seq that was current at their time. Labels carry the event kind or audit kind, never a payload. A page owns the audit markers from its first event up to the next page's first event, so none repeats or goes missing, and markers never reach past the viewer's grant. The wire request is `replay.points` (doc 02). The scrubber pane shows the list as "Points in time" (an optional `IReplayPointClient` capability of the replay client, so a client without it shows no list): each row jumps the cursor to that seq, audit rows use the accent text token, and every colour comes from theme tokens (doc 93).
- **What If** ships contracts and a deterministic fake runner now. The metric spec is canonical JSON hashed with SHA-256 before any branch starts; a mismatch aborts the run.
- **What If quota refund (PROPOSED).** A branch that fails because of infrastructure (provision, collect, push or teardown stage) refunds its quota grant; a branch that fails on its own merits (a task fails or reports `Completed=false`) does not. A CI failure is a measurement, never a failure. `ISandboxQuota.RefundAsync` is idempotent per grant.
- **What If refusals abort one branch (PROPOSED).** A quota or Work-Life window refusal aborts only that branch: the other branches still run and are scored, the ranking excludes it, and the report lists it as Aborted with the reason. A guard violation (token, egress, non-sandbox ref) still aborts the whole run.
- **What If host ports (PROPOSED, 2026-12-09).** `Bazaar.Server.WhatIf.Host` (component `what-if-host`, soft dependency on `time-machine`) binds two ports: the fork source over `IForkService`, requested as the owner and refused if the "sandbox" GC is the live GC; and the report sink over `IGcLogWriter`, one `system` entry with the payload `{"kind":"what_if_report","text":...}` and a client message id derived from the report hash, so a retry adds nothing. A missing module degrades the port and names it; it never throws at registration. An invalid `what_if.reputation_weight` degrades to 0 and is reported as the degraded part `what-if:settings`. **Still unbound:** `ISandboxVmHost` (and the push gate and quota). The VM module has no sandbox-profile port (create a no-egress, no-mount VM from the two images and run a harness task in it), and the doc does not say how a branch task string becomes a harness run. Owner decision needed before it is built.
- **What If sandbox flow (PROPOSED, 2026-12-09; owner name pending).** Binds `ISandboxVmHost`, the push gate and the quota in `Bazaar.Server.WhatIf.Host`. One branch run: (1) the quota port grants or refuses; (2) `ISandboxVmProvisioner` (doc 16 "Sandbox VM port") gives a Running Linux VM keyed by a fresh sandbox id; (3) the session waits for its guest channel (`Bazaar:WhatIf:Host:GuestWait`, default 2 minutes) and for each task calls `ISandboxHarness.RunTaskAsync(SandboxHarnessRequest(RunId, Branch, SandboxId, Task))`, in order; (4) collection runs, in the guest through the channel, the CI command (`Bazaar:WhatIf:Host:CiCommand`, default `dotnet test`, `CiPassed` is exit code 0 and not timed out, timeout `CiTimeout` default 30 minutes) and `git diff --numstat` against the fork base (`DiffLines` is added plus deleted lines), then asks `ISandboxHarness.ReviewAsync` for the `ReviewBand` and sums the tokens of every harness call; (5) the push gate runs `git bundle create` in the guest, reads the bundle through the channel (size cap `BundleMaxBytes`, default 256 MiB) and hands it to `ISandboxRefPusher.PushBundleAsync(ref, bundle)`, host side, so no credential enters the VM; the ref must pass `SandboxRequestGuard` (under `sandbox/`, never the default branch); (6) teardown retires the VM in every case, with a 60 second limit that ignores the caller's token. `ISandboxHarness` is the one place a task text becomes a coding-harness run (doc 17 "VM execution"): a coding session as a sandbox principal with no Passport and no push tool whose tools execute in that guest. `ISandboxHarness` and `ISandboxRefPusher` are ports in `Bazaar.Server.WhatIf.Abstractions`; their production bindings are in "What If production bindings" below (PROPOSED, 2026-12-12), and unbound they degrade with a health reason, so a run ends as a failed branch at stage `task` or `push` and never runs on the server. **Quota:** `ISandboxQuota` is a Postgres ledger (`what_if_quota_grant`): a grant is refused outside the allowed windows (`Bazaar:WhatIf:Host:AllowedWindows`, default `Break,Off`) and past `Bazaar:WhatIf:Host:MaxBranchesPerDay` (default 6, counted over a rolling 24 hours, refunded grants do not count); refunds are idempotent per grant id. It reads no agent's Work-Life state, because a What If run has no agent; tying the window to the owner's own schedule is OPEN.
- **What If production bindings (PROPOSED, 2026-12-12; owner name pending).** The two ports the sandbox flow left open get production bindings, each its own module, so a run goes end to end on a real host. Everything below is additive to "What If sandbox flow"; nothing in it loosens a rule there.
  - **Workspace preparation.** `ISandboxHarness` gains `PrepareWorkspaceAsync(SandboxHarnessRequest)` (additive; the default does nothing). `VmSandboxVmHost` calls it once the guest channel is up and before it reads the base commit, so the checkout is the harness's job, as the port already says. The binding bundles the operator's source repository on the host (`git bundle create --all`, `Bazaar:WhatIf:Harness:SourceRepoPath`; unset means the run ends as a failed branch at stage `task`, never a checkout from anywhere else), writes the bundle into the guest beside the repository path through the channel (hash-checked, size cap `Bazaar:WhatIf:Harness:BundleMaxBytes`, default 256 MiB), and the guest clones it to `RepoPath`. No credential and no remote URL enters the guest.
  - **Harness (`Bazaar.Server.WhatIf.Harness`, component `what-if-harness`, binds `ISandboxHarness`).** A small tool loop over `IModelGateway` as the **system agent `bazaar-what-if`** (no agent row, no Passport; its model whitelist is declared through `ISystemAgentPolicySource` from `Bazaar:WhatIf:Harness:Models`, empty means no policy and a run ends as a failed branch at stage `task`). It is deliberately not the agent-keyed tool gate of doc 17: that gate keys grants and trace rows on an agent, and a sandbox has none. The tool set is fixed in code and cannot be widened by the task text or the model: `shell` (argv, no shell string, run in the guest under `RepoPath`, output capped), `read_file` and `write_file` (guest paths under `RepoPath` only, through the channel), and `finish`. There is no push, merge, network or credential tool. Limits: `MaxTurns` (default 24), `MaxOutputTokens` per call, `ToolTimeout` (default 5 min), `TaskTimeout` (default 30 min); a limit ends the task as not completed with a short code, never an exception. The task text is operator or agent text and is placed in the user message; tool output is returned as tool messages and treated as untrusted. Tokens are the gateway's usage, summed per call.
  - **Review.** `ReviewAsync` stages the guest tree, reads `git diff --cached HEAD` (capped), asks the model with no tools for one JSON object `{"band":"low"|"medium"|"high"}`, and maps it to the review band. Anything else, a refused call or a gateway failure is `High` (changes requested): a review that cannot be read never approves.
  - **Ref pusher (`Bazaar.Server.WhatIf.Push`, component `what-if-push`, binds `ISandboxRefPusher`).** Host side only. It needs a dedicated host checkout (`Bazaar:WhatIf:Push:CheckoutPath`, created by the git engine so it has its repository marker and an `origin`); unset degrades the port by name. For one push it checks the ref with `SandboxRequestGuard.IsSandboxRef`, writes the bundle to a private temp file, runs `git bundle verify` and `git fetch` with `fetch.fsckObjects`, hooks off and no prompt, into the checkout, checks the result out as the sandbox ref, and pushes it through `IGitRemoteTransport` (the leased host credential, never the guest's). Pushes to one checkout are serialised. The temp file is removed on every path. It opens no pull request.
  - **Process-guest sandbox rows.** On a host with no VM backend, `Vms:ProcessGuest:ProvisionSandboxes` (default false; needs `Enabled` and `AcknowledgeNoIsolation`) lets the process guest module supply the sandbox VM port as it supplies the agent pair (doc 16 "Sandbox rows for the process guest"). A real backend is never touched. A process-guest sandbox has no isolation, which the operator acknowledged; the egress and no-secrets rules of the port still hold because the port, not the guest, enforces them.
  - **Quota.** The binding stays the Postgres ledger of the paragraph above. The per-agent token quota of doc 06 does not apply: a What If run has no agent, so its cost is bounded by `MaxBranchesPerDay`, `MaxTurns` and `MaxOutputTokens`. Whether the run's tokens should count against a company figure is OPEN (the owner decided on 2026-12-10 that there is no company-wide token quota).
  - **Proof.** A host-composition test runs a What If request against the real host graph, a real Postgres, the real guest agent as a process guest and a scripted model: provision, clone, task, collect, push to a local bare repository, teardown, report in the GC log. It proves the host side; it does not prove a hypervisor, vsock or isolation.
- **Playtest guest provider (PROPOSED, 2026-12-09).** `Bazaar.Server.Playtest.Vms` (`playtest-vms`) implements `IPlaytestGuestProvider` over the sandbox VM port. `GetGuestAsync(buildRef)` provisions one Linux sandbox VM per build ref, waits for its channel, and delivers the build with `IPlaytestBuildSource` (a port in `Bazaar.Server.Playtest.Abstractions` that lists the build's files with a SHA-256 each; unbound it degrades and every run ends `ProfileRejected`), writing each file with `PutFileAsync` under the guest project root. The provider attests `HostProfile(NoSecrets: true, EgressDenied: true)` only because the VM port guarantees both. A guest is reused for the same build ref while the run is active and retired after `Bazaar:Playtest:Vms:IdleTimeout` (default 30 minutes) or when the provider is disposed.
- **Playtest directory build source (PROPOSED, 2026-12-09).** `Bazaar.Server.Playtest.Vms` ships the first `IPlaytestBuildSource`, `DirectoryPlaytestBuildSource`, registered only when `Bazaar:Playtest:Vms:BuildRoot` names an absolute host directory. A build ref is a directory name under the root (`[A-Za-z0-9._-]{1,64}`, not `.` or `..`); the build is that directory's tree. Symlinks and reparse points are never followed or listed, a path is checked to stay inside the build directory after resolution, files are hashed as they are listed (SHA-256, lower-case hex), and a tree over `MaxFiles` is refused, not cut. Where builds come from (an export step, a CI artifact) is the operator's; this source only serves what is already on disk.
- **Sandbox bindings that need an owner decision (OPEN, 2026-12-09).** (1) `ISandboxRefPusher` over the GitHub module: the module's push guard (`GitWorkspace.ValidatePushBranch`) allows only `agent/*` and never the default branch (C05); pushing `sandbox/*` widens that guard, so it needs the owner's approval of the new prefix before any code. (2) `ISandboxHarness` over the coding runner: the model loop that exists (`SubagentRunner`) runs only under a running agent turn, with that agent's model whitelist, tool allowlist, taint and GC; a What If branch has no agent, so the owner must choose which identity runs sandbox tasks (a dedicated sandbox agent, or a named existing agent) and which model whitelist it uses. The harness must also place the repository in the guest at `RepoPath` (a host-side `git bundle` of the clone, written with `PutFileAsync`, then cloned in the guest, because the guest has no network and no mount); the run request carries no repository id yet, so that needs a field.
- **What If review band (PROPOSED).** The review band is the reviewer's verdict concern level: Low = approve, Medium = approve with comments, High = changes requested. It is not an approval tier (Tiers 0 to 3) or a reputation band (Unproven to Strong).

## Questions for the owner
1. Fork: copy messages or link read-only? Default: link, plus a Vault branch. Copying changes the fork data shape, so it stays a question.
2. Lucky wake: the 06 `brainstorm` wake reason, once per opted-in agent per run, instead of any 13 override? Default: yes. This sets the wake-reason set in 06, so it stays a question.
3. Playtest Tier B capture (window only, started by the owner) is not in the C17 list of client-side exceptions. Ratify it as a Bazaar.Windows exception, Tier B only? Default: yes.
4. Mirror profile storage: encrypted Postgres (default) or Vault Markdown, as the C38 principle would suggest? Default: Postgres, because a git-history profile is hard to erase and it is a model, not a written artifact. Counsel to confirm. This is a storage-layout choice, so it stays a question.
5. Vent drafts: private GC entries (default) or Vault notes under the C38 principle? Default: GC entries, encrypted per person. This is a file and storage layout choice, so it stays a question.

MOVED TO SETTINGS: ward.min_stay_minutes, ward.admission_mode, ward.discharge_by, ward.curfew_behaviour, vent.required_before_card, vent.publish_target, what_if.reputation_weight, replay.default_view, mirror.signal_kinds, mirror.evidence_threshold, mirror.allow_rewrite_offers, mirror.model_source, lucky.run_minutes, lucky.max_ideas, lucky.max_runs_per_day, lucky.participation, lucky.cards_from_ideas, playtest.capture_interval_seconds, playtest.hosted_vision, sidewalk.daily_token_cap (DECISIONS-LOG round 13)

ANSWERED: erasure is per-person encrypted payloads with key destruction and tombstones from day 1; legal sufficiency still needs counsel (DECISIONS-LOG round 2, C01).
ANSWERED: Sidewalk wake rule follows the general rule: mentions and owner messages wake; Skimmer promotion is capped (DECISIONS-LOG round 3, C08).
ANSWERED: loop-guard trip goes to the Psych Ward on any trip, with no separate 15-minute break (DECISIONS-LOG round 9, C34).
