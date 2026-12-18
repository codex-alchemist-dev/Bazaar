# Freehand adoption for Bazaar's agent harness (2026-12-18)

Status: RESEARCHED. The doc amendments are in docs 06 and 17 (PR #2870, corrected and extended in the follow-up docs PR). The owner answered the open questions on decision cards on 2026-12-18 (section 6); those answers are owner decisions, and the build details around them stay PROPOSED.

## 1. The source

- Paper: *Freehand: The Bitter Lesson Comes to Agent Harnesses*, arXiv 2612.02442 v2 (9 Dec 2026). Authors: Zezi Zeng, Yuke Zhao, Muzhao Tian, Yifan Yang, Qi Dai, Bei Liu, Kai Qiu, Zhaoxin Luo, Ji Li, Rao Fu, Carlos Castro, Shengyu Fu, Bohan Zhuang, Jihua Zhu, Chong Luo (Xi'an Jiaotong University, Zhejiang University, Fudan University, Microsoft; work done partly at MSRA).
- Code: https://github.com/microsoft/FreeHand, MIT licence (checked: the repository's `LICENSE` file is the plain MIT text, "Copyright (c) Microsoft Corporation"). MIT code may be combined with AGPL-3.0, but nothing here copies it: every change below is a fresh C# design in Bazaar's own modules.
- One-line rule of the paper: *give the model a shell, its own memory, and a meter, and let it decide everything else.* Permissions, sandboxing and total budgets stay with the host.

### What the paper measured

| Claim | Evidence in the paper |
|---|---|
| On frontier models (GPT-6-astra, Claude Opus 5.5, Gemini 4 Carbon) Freehand beats every first-party harness (Codex, Claude Code, Gemini CLI) in all 11 settings | +5.1 points on average, 45% lower cost per task, fastest on average (Table 2) |
| **On lower-tier models the order reverses** | Terminal-Bench 4: Codex beats Freehand by 5.7 points on GPT-6 Sol, Claude Code by 6.7 on Claude Sonnet 5.5, DeepSeek Harness by 5.1 on DeepSeek V4.1 Flash (Figure 5) |
| Prescriptive prompt plus many tools is the main cost and accuracy loss | Putting Codex's prompt and 22 tools back into the Freehand loop: −3.8 points and +67% cost on ALE, −2.5 points and +52% cost on TB4 |
| Fixed timeouts are expensive | A 30 s cap turned one wait into 334 polling calls ($71 vs $2.47); mini-swe-agent's cap interrupted 60% of TB4 tasks |
| Self-managed context saves cost, not accuracy | Replacing it with 90% auto-compaction: same score, +18% cost (ALE), +5% (TB4); on multi-hour tasks input tokens fell 58% |
| Heavy prompts cause false refusals and over-reliance on the user | Codex's prompt alone caused 10/10 turn-1 refusals of a benign protein-docking task; Codex halted asking the user for a PDF that public sources could replace |
| Runtime reminders double turns | Claude Code injected 38–199 reminders per task |

The paper's own boundary matters most for Bazaar: **the gain is for frontier models only**. Bazaar runs both tiers on purpose: frontier seniors (Claude architect, Gemi research lead, ChatGPT planning; doc 07 roster, doc 15 "senior peer") direct cheaper juniors (Charles, the junior swarm, DeepSeek implementer, local 3B/7B models; docs 05, 07). So nothing below removes a crutch from the junior tier.

## 2. Bazaar today, in Freehand's terms

Checked against `main` at 4f52a9ff.

| Freehand axis | Bazaar today | Where |
|---|---|---|
| A1 Strategy: prompt | System section = Soul charter (Vault) + tool schemas, budget `runtime.budget.system_tokens` 4000. Several context sources add instructions: onboarding, wrap-up, revive, the objective-anchor drift sentence, the permission snapshot | doc 06 "Context assembly"; `SoulContextSource`, `OnboardingContextSource`, `ObjectiveAnchorContextSource` |
| A1 Strategy: runtime reminders | `RepeatNudge` adds "a different approach is needed" after 2 identical calls; drift sentence in project GCs | doc 17 "Tool-result pipeline"; `Turns/ToolResults/RepeatNudge.cs` |
| A2 Execution: tools | Coding harness: `read`, `list`, `glob`, `search`, `edit`, `patch`, `shell`, `git_diff`, `git_commit`, `git_push_draft_pr`, `repo_map`, `run_checks`, `review`, `subagent_spawn`, `code_blast_radius`; plus coordination tools (`gc.*`, `kanban.*`, `ryusei.*`, `memory_*`, `council.*`, `skills.load`, `screen.*`). Tool descriptions carry worked examples for small models | doc 17 "Tool set", "Tool ergonomics for models" |
| A2 Execution: the shell | `shell` takes argv (no host shell) and runs in the agent's **Linux** VM as a non-admin user, in the task worktree. Worktrees live on the host's work share and every VM reaches them as a network drive (doc 17 "Guest worktree root"; doc 16 mounts); nothing is stored per VM. Model-set model-set `timeout_seconds` 1 s to 2 h, default 15 min. **There is no shell into the agent's Windows VM** | doc 17 "Shell and run_checks handlers"; doc 16 `vm.exec.*` |
| A2 Execution: timeouts | **The dispatcher stops every tool call at 5 minutes** (`Bazaar:AgentTurns:Tools:ToolCallTimeout`) and **every turn at 10 minutes** (`TurnRunnerOptions.WallClock`), with a step cap of 40. So the shell's own 15-minute default and 2-hour maximum can never be reached | doc 06 "Work loop at 10x agents" item 2; `ToolDispatcher.cs`; `TurnRunnerOptions.cs` |
| A3 Memory | Append-only turn history; threshold compaction at min(80% W, W−O−64k) that clears old tool results (summarising not built); 32 KiB result spill to a file with head/tail preview | doc 17 "Tool-result pipeline"; `HistoryCompactor.cs` |
| Meter | The model sees nothing about its own spend, context size, steps left or time left. Usage goes to `gw_usage` and the token quota (doc 48 section 11) only for the host | doc 05, doc 06 "Token quota in the turn loop" |
| Boundaries | Already host-side, as Freehand asks: tool policy in `ToolDispatcher` (never in the prompt), taint, approvals, VM sandbox, egress allowlist, per-agent token quota, loop guards | docs 06, 15, 16, 17 |

Bazaar is already Freehand-shaped where it matters most: enforcement lives in the host and VM, not in prompt rules (doc 17: "The server enforces it in tool dispatch, never in the prompt"), a reply with no tool call ends the turn, and each agent owns a full VM. The gaps are execution limits, the missing meter, the fixed tool vocabulary and prompt for seniors, and memory management.

## 3. Proposals, ranked by expected impact

Impact estimates lean on the paper's numbers and are unmeasured for Bazaar's models. Every frontier-only change is gated by measurement (proposal 3).

### P1. Let a command run as long as the agent asked (both tiers) — highest impact, smallest change
- **Gap.** The 5-minute dispatcher limit and the 10-minute turn wall clock override the shell's model-set timeout. A senior that starts a 15-minute build gets a timeout at 5 minutes and must poll, which is the paper's most expensive failure (10x to 14x cost).
- **Change.** (a) A tool that takes a model-set timeout (`shell`, and `run_checks` with its configured command timeouts) declares it to the dispatcher; the dispatcher's per-call limit becomes the tool's own limit plus a grace, never less, capped by doc 16's `vm.exec.max_timeout_h`. Tools without one keep `ToolCallTimeout`. (b) The turn wall clock is already checked only at step boundaries (`TurnRunner`), but a step that ends past the deadline ends the turn before the model has read its result, so a long build is paid for and then thrown away. The runner gives the model one final call to read that result and reply (no further tool call is run). The lease heartbeat already keeps a long step alive (doc 06 "Slow turns and crashed turns").
- **Tiers.** Both. A junior keeps the default 15 minutes unless it asks otherwise.
- **Safety.** Unchanged: the guest kills the process tree at the timeout, quotas and the kill switch still bite, cancellation still reaches the guest.
- **Owner decision (card, 2026-12-18): "2 hours, token cap".** `freehand` turns run up to 2 hours with a runaway floor of 200 steps; `guided` keeps 10 minutes and 40 steps.

### P2. A meter after every step (both tiers)
- **Gap.** The model cannot see context size, tokens used, quota left, steps left or time left, so it cannot decide when to prune, stop or hand over.
- **Change.** After each tool result the runner appends one server-authored line, for example `[bazaar] step 12/40 | context 31k tokens | turn 84k in (61k cached) 9k out | quota left: hour 410k, day 2.1M | 6 min elapsed, 54 min left`. Tokens only, no money: Resource Economy is REJECTED and quotas are tokens (doc 48 section 11). The line is data, never an instruction; it is not budgeted and not stored as history the model can edit.
- **Tiers.** Both. For juniors it replaces guesswork; for seniors it is the lever that makes P4 and P5 work.

### P3. Two harness profiles, chosen per agent and proven by measurement
- **Gap.** One harness serves every model. The paper shows the same harness that helps a junior by 5 to 7 points costs a senior 5 to 7 points.
- **Change.** A per-agent **harness profile**: `guided` (today's harness, the default) or `freehand` (P4 to P6 on). The profile is stored with the agent's model policy and shown in the client.
- **Owner decision (card, 2026-12-18): "You set it, no test".** The owner sets each agent's profile; no bench or comparison is required. The bench and team-loop run (doc 34) remain available for the owner to consult, but they gate nothing. The paper's warning stands as advice only: smaller models lost 5 to 7 points under Freehand.

### P4. Freehand profile: short descriptive prompt, no workflow rules, no reminders (senior tier)
- **Gap.** Context sources add how-to instructions; `RepeatNudge` and the drift sentence are runtime reminders; tool descriptions carry examples written for 3B models.
- **Change.** In the `freehand` profile the System section is the Soul charter (identity and role, which is Bazaar's, not a workflow) plus a fixed runtime description of about 200 words that says only how the loop works: what one tool call does, that a reply without a tool call ends the turn and is posted to the trigger GC, what the meter shows, where the editable transcript is (P6), and that boundaries (approvals, quotas, guards) are enforced by the server. Context sources keep their **facts** (the card, the objective, the hand-over) and drop their **advice**; `RepeatNudge` is off; tool descriptions use a short form. The hard loop guard, Psych Ward admission and every approval gate stay exactly as they are (DECIDED C34, doc 15).
- **Tiers.** Seniors only. Juniors keep every instruction and nudge.

### P5. Freehand profile: shell first, fewer tools (senior tier)
- **Gap.** Fifteen coding tools plus coordination tools inflate the static prefix and, per the paper, pull a frontier model into many small calls (−2.5 to −3.8 points, +52% to +67% cost when restored).
- **Change.** In the `freehand` profile the coding offer is `shell` plus the tools that cross a host boundary: `git_push_draft_pr` (Post, approval-gated), `run_checks` (server-owned verification), `review`, `subagent_spawn`, and the coordination tools (GC, board, memory, Council, skills). Those carry the permission, taint and approval checks, which stay on the host. File tools (`read`, `list`, `glob`, `search`, `edit`, `patch`, `repo_map`, `git_diff`, `git_commit`) are not offered: the shell does that work on the same worktree (on the host's work share, mounted in the VM) inside the same path jail.
- **What this changes for safety.** Nothing: `edit` and `patch` are already "Read (in worktree)" class, and `shell` is Exec with the same jail, empty environment, redactor, taint marking and egress allowlist. The prior-read rule (doc 17) applies to the `edit` tool only, so it simply is not in play.
- **In-VM `bazaar` command (owner decision, card 2026-12-18: "Build it now").** The coordination tools are also reachable from the shell as a `bazaar` command baked into both VM images, so a senior can script them (the paper's single-tool ideal). The command holds no secret (round 2, C05): it talks only to the VM's own guest agent, which forwards the call over the guest channel (Hyper-V socket or vsock, doc 16). The host knows which agent a guest channel belongs to, takes the call as a tool call of that agent's running turn, and runs it through the same `ToolDispatcher` (policy, taint, approvals, loop guard, audit). With no running turn the call is refused. Chat and hand-offs still post through the agent post path, so they appear as GC messages (owner rule: GCs are visual). Design in doc 17 "In-VM bazaar command".

### P6. Freehand profile: the agent edits its own context (senior tier, long turns)
- **Gap.** History only grows until the 80% threshold clears old results; summarising is not built. The paper measured 5% to 18% lower cost on long tasks (and −58% input on multi-hour ones) at the same accuracy when the model prunes for itself.
- **Owner decision (card, 2026-12-18): "Constellation memory".** The editable working context lives in Constellation memory (doc 08), not in a file. In the `freehand` profile the runner keeps the turn's working history as one agent-private working-context entry in Constellation, written after each step. The agent reads and edits it through tools (`context.read`, `context.replace`), which the in-VM `bazaar` command also exposes, so the shell can still drive it. Before the next model call the host checks an edited version: valid gateway message shape, the protected entries unchanged (System section, Inbox, permission snapshot, newest tool result), and no larger than before. A rejected edit is reverted and the next result says why. Threshold compaction stays on as the backstop. The entry is a working note, not a memory proposal: it ends with the turn and is never promoted into long-term memory on its own.
- **Invariants that do not move.** The `turn_step` rows stay append-only and are the audit record; the transcript is only the view sent to the model. Session taint never lowers when tainted text is removed (doc 15: hard taint is an invariant). Edits are logged as a step kind with the before and after hashes.
- **Images.** Because the transcript is in the provider's native shape, a senior can add a cropped screenshot from its VM as an image block and remove it later, which replaces separate capture-and-view calls in GUI work. Image blocks count toward the result size caps and are tainted like any tool output.

### P7. Give the shell a Windows target (both tiers)
- **Gap.** The owner's expectation is that agents have the Linux shell and the Windows terminal. Today only the Linux VM is reachable; the Windows VM has a guest agent (doc 16) but no model-facing shell.
- **Change.** `shell` gains `vm: linux | windows` (default `linux`); the Windows target runs PowerShell or cmd by argv as the non-admin guest user under the same `vm.exec.*` limits, jail and redactor.
- **Owner decision (card, 2026-12-18): "Yes, same tool".**

### P8. Seniors write the juniors' briefs and choose their subagents
- **Gap.** `runtime.subagent_model_rule` defaults to `cheapest_allowed`, and juniors get fixed context-source instructions. The paper names "let the model decide how to divide work among sub-agents" as the next step.
- **Change.** In the `freehand` profile a senior's `subagent_spawn` may name the child's model (inside the parent's whitelist, unchanged deny-by-default) and the child's profile (a junior child stays `guided`). The brief the senior writes is the child's task text. No new authority: depth, concurrency and step caps stay.

### P9. Keep enforcement out of prompts (already the rule; keep it)
The paper's false-refusal case is a reminder that safety text in a prompt costs accuracy. Bazaar already enforces in the dispatcher, the VM and the gateway. New modules should keep doing so: a brief that adds "do not" lines to a frontier agent's context should instead add a policy entry.

## 4. Not adopted, and why

- **Dropping the hard loop guard, the step cap or quotas for seniors.** The paper keeps "total budgets" with the host. The loop guard and Psych Ward are DECIDED (C34); the token quota is the per-agent budget. Only the *advisory* nudge goes.
- **Dropping read-before-edit for juniors.** It protects data from weak models; the paper's crutch evidence supports keeping it there.
- **Moving any check into the VM.** Coordination, push, merge and approvals keep their policy, taint and approval checks on the host; the in-VM `bazaar` command only forwards calls to them (P5).
- **Copying Freehand's Python loop.** Bazaar's turn loop (doc 06) already has the observe–reason–act core with durable steps; only its decisions change.

## 5. Docs amended

- PR #2870: doc 06 "Harness profiles (Freehand adoption)" and doc 17 "Freehand profile and model-set timeouts" (PROPOSED).
- Follow-up docs PR: the owner's card answers recorded (DECISIONS-LOG round 51), the worktree wording corrected, the working context moved to Constellation, and doc 17 "In-VM bazaar command" (PROPOSED).

## 6. Owner answers (decision cards, 2026-12-18)

1. **How an agent gets `freehand`:** "You set it, no test". The owner sets it per agent; nothing is measured first.
2. **Windows shell:** "Yes, same tool". `shell` takes `vm: linux | windows`, with the same jail and limits.
3. **Turn length:** "2 hours, token cap". `freehand` turns run up to 2 hours with a runaway floor of 200 steps, and the token quota is the real budget. `guided` keeps 10 minutes and 40 steps.
4. **Editable working context:** "Constellation memory", reached through tools (and through the in-VM command).
5. **Coordination tools inside the VM:** "Build it now", including the secret-free path back to the host; GC visibility is kept.
6. **Meter:** tokens only, never money. This follows from Resource Economy being REJECTED, so it was not put to the owner.

## 7. Implementation waves (after the docs PR merges)

| Wave | Work | Module |
|---|---|---|
| 1 | P1 per-tool timeout declaration in the dispatcher and step-bounded turn clock; P2 meter line | `Bazaar.Server.Agents` (turn runner, dispatcher), `Bazaar.Server.CodingRunner` (shell, run_checks declare limits) |
| 2 | P3 profile on the model policy, owner-set, offer filter, turn limits per profile, admin and client display | new `Bazaar.Server.Agents.HarnessProfile` (+ `.Abstractions`) |
| 3 | P4 runtime description and fact-only context sources; P5 freehand offer set | `Bazaar.Server.Agents.HarnessProfile`, context sources in their own modules |
| 4 | P6 working context in Constellation with host validation; image blocks | new `Bazaar.Server.Agents.SelfContext` (+ `.Abstractions`) over Constellation |
| 5 | P7 Windows shell target; P8 senior-chosen subagent model | `Bazaar.Server.CodingRunner`, `Bazaar.Server.Subagents` |
| 6 | In-VM `bazaar` command: guest-agent forwarder, host tool-call frame, CLI in both golden images | new `Bazaar.Server.Coding.GuestTools` (+ `.Abstractions`), guest agent, image build |

Each wave lands with tests. Switching an agent to `freehand` is the owner's call alone.
