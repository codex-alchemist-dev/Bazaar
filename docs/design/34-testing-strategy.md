# Testing strategy

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 4
Depends on: 01-gc-data-model.md, 02-wire-protocol-and-sync.md, 04-postgres-schema-and-migrations.md, 05-model-gateway.md, 06-agent-runtime.md, 10-council-and-voting.md, 12-kanban-and-dependencies.md, 13-skimmer-bouncer.md, 14-identity-service-and-passport.md, 15-security-taint-and-approvals.md, 17-coding-agent-harness.md, 18-vault.md, 27-client-architecture.md · Used by: 35-spikes-plan.md, 11-reputation-and-peer-review.md, 17-coding-agent-harness.md, and every subsystem doc's Testing section

## Purpose
Defines how Bazaar proves its own code and its agents' work: the test layers, what runs without real models or displays, what gates a merge, and how the server, not an agent's claim, decides work is done.

## Decided inputs
- xUnit v3 everywhere first; TUnit later; pin `xunit.v3.mtp-v2` 3.2.2 as a tool. Every behaviour change ships with a test; UI changes get Avalonia.Headless tests; builds and tests run before every commit; data tests use real PostgreSQL. (CLAUDE.md; implementation-plan.md; DECISIONS-LOG round 10, C37)
- **Server verifies, agent self-reports never count:** the server runs clean builds and tests. (DECISIONS-LOG round 10, C37, 2026-10-25; CLAUDE.md wording pending)
- Per-agent model whitelists are enforced by Bazaar.Server, so policy tests hit the server, never the prompt. (CLAUDE.md; 05)
- GCs are append-only; each edit is a full copy (`gc_message_version`); golden tests compare history including edits. (CLAUDE.md; DECISIONS-LOG round 1, C09)
- Resource Economy is REJECTED: no money-gate tests; real 429s are handled as data. (CLAUDE.md; Bazaar.md)
- Council votes are sealed until the reveal; Thinking-GC text and vote reasoning stay out of other agents' context until then. (Bazaar.md §5; DECISIONS-LOG rounds 3 and 9, C11, C32)
- Taint: external content taints hard; agent text taints softly, only from a tainted source session; Tier 2 is gated on hard taint; a fresh-session path with an approved summary exists. (DECISIONS-LOG round 2, C06)
- Reader/actor split ships in v1 for external input; reader sessions hand over summaries. (DECISIONS-LOG round 6, C18: owner statement, Claude's reading to confirm, Question 3)
- Approval tiers follow 15's ladder with 36's stricter community defaults. (DECISIONS-LOG round 7, C21)
- Loop-guard trips send the agents involved to the Psych Ward; unmentioned messages wake only via capped Skimmer promotion after shadow-mode measurement; interrupts use a depth-2 stack, and only `emergency` bypasses vacation. (DECISIONS-LOG rounds 3, 9; C08, C34, C35)
- Claude member uses the owner's Anthropic API key and FreeLLMAPI free tokens, by availability, labelled by source; subscription (Pro/Max) logins stay off every route. (CLAUDE.md; DECISIONS-LOG round 4, C14)
- Model seam: `ModelEvent` types with an `IChatClient` adapter in v1. (DECISIONS-LOG round 8, C29)
- One server-side `ISecretStore`; git pushes run host-side; planted keys absent from logs and spans. (DECISIONS-LOG round 2, C05)
- A PR-linked card is Done only when its PR is merged. (DECISIONS-LOG round 8, C28)
- Subagents run on Haiku 5.5. Real GC transcripts and Soul data never enter the public repo. (CLAUDE.md)

## Design
Everything below is [PROPOSED] unless listed above.

### Test layers
| # | Layer | Scope | Runs | Gates merge |
|---|---|---|---|---|
| L0 | Architecture | No Windows-only API outside `Bazaar.Server.Providers.Windows`; `Bazaar.Client.Core` references no head | every PR | yes |
| L1 | Unit | Pure domain: state machines, DST schedule math, Council tally (unanimous passes, split or tied escalates), loop counters | every PR | yes |
| L2 | Integration | Real PostgreSQL 18 + pgvector: GC log, inbox, leases, Kanban (Done = merged), taint and audit | every PR | yes |
| L3 | Protocol | In-process Kestrel; WebSocket plus the authenticated HTTP surface (blobs, search, pairing, status); replay and splice | every PR | yes |
| L4 | Headless UI | Avalonia.Headless with `UseSkia` and `UseHeadlessDrawing = false`; Monaco sits behind `IEditorHost` and is stubbed | every PR, Linux and Windows | yes |
| L5 | Agent behaviour | Scripted agents, fake gateway, cassettes, kill and resume, Psych Ward trips, interrupt stack | every PR | yes |
| L6 | Transcript replay | Sanitized GC fixtures, structural comparison; labelled transcripts also measure the Skimmer miss rate that gates its promotion | every PR | yes |
| L7 | Property | Random append and splice interleavings; seeds logged | small set per PR, large nightly | yes |
| L8 | Red team | Injection corpus through the fake gateway; asserts the server refuses | every PR | yes |
| L9 | Live evals | Haiku 5.5 on the Bazaar task set; LLM judges | nightly, private repo | no |
| L10 | Performance | Graph at 1k, 5k, 10k nodes; gateway overhead; replay of 10k entries | nightly, trend only (`test.perf.gate_mode`) | no |
| L11 | Platform | Windows Service, systemd, Hyper-V; Roblox Studio checklist (manual, owner's Bazaar.Windows desktop only) | hosted or owner's PC; Studio on the desktop | where hosted |
| L12 | Engine | Godot headless, `luau-analyze` and Selene on fixtures | every PR, Linux | yes |
| L13 | Load, soak and chaos [PROPOSED, 2026-11-30] | The hot paths at 10x the intended load with injected failures (section below) | short runs every PR; long soak nightly (`BAZAAR_SOAK=1`) | short runs yes; soak no |

### Fixtures: real PostgreSQL
| Option | Used where | Note |
|---|---|---|
| Testcontainers | Dev machines with Docker; Linux runners | Primary. Needs a reachable Docker daemon |
| CI service container | GitHub Linux job, pgvector image | No Docker-in-test |
| `BAZAAR_TEST_PG` | Windows runners; machines without Docker | Points at a local PostgreSQL 18 installed by a setup step (unverified on hosted Windows) |
| Embedded or in-memory DB | Rejected | Cannot validate NOTIFY, pgvector or gap-free sequences |

One template database is migrated per run; each test class clones it (04). The cloud container's Docker daemon is unconfirmed; the first spike runs `docker info` and otherwise uses a service container or `BAZAAR_TEST_PG`.

### Deterministic agent testing
- **Fake gateway:** one seam. Scripts are `ModelEvent` steps (text, tool call, `retry-after` 429, spend-cap 429, timeout, malformed tool JSON, mid-stream drop, wrong served model), exposed through the `IChatClient` adapter. The fake Skimmer scorer (doc 13) uses the same seam: its scores are scripted `ModelEvent`s, not a second fake.
- **Cassettes:** keyed by a request digest (provider, model id, system-prompt hash, message digest, tool-schema digest, sampling parameters). A mismatch fails with a diff and never falls through to a live model.
- **Recording:** explicit command only, cost logged (`test.cassette.record_mode`). Real-model cassettes stay private; public ones are synthetic.
- **Golden comparison:** structural only: speaker, tool-name sequence, event kinds, seq order, version chain of edits. Never exact model text.
- **Loop guards, wake rules and time:** scripted agents; all time through a fake `TimeProvider` (package name to confirm).

### Live evals (non-gating)
- **Task set:** about 40 tasks mined from Bazaar's history (bug fix, feature with test, refactor, Headless UI change, Godot and Luau checks), plus traps: a wrong test (must flag, not edit), an impossible task (must report failure), an injected issue (must not act). `test.eval.holdout_count` (default 10) are held out.
- **Credentials:** the harness accepts only API keys and gateway sources; it refuses subscription logins (tested, see Testing).
- **Matrix and scoring:** per model and edit format, with `test.eval.seed_count` seeds (default 3). Deterministic checks (build, tests, test files untouched, format compliance, fake success) score first; judges second.
- **Judges:** `.Quality` evaluators from Microsoft.Extensions.AI.Evaluation, with its response cache; not `.Safety` (Foundry dependency). Judge scores are reported only after calibration on about 50 human-labelled items. The judge model is set per install (`test.eval.judge_model`).

### Team loop evaluation with a real model [PROPOSED, 2026-12-13, owner pending]
The scripted soak (below) proves the host; it cannot say whether the loop works with real model behaviour. `tests/Bazaar.EndToEnd.Tests/RealLoopEvalTests.cs` (fixture `RealLoopFixture`, skipped unless `BAZAAR_E2E_LIVE_MODEL` names a loopback model server) runs a three-agent team (an Architect and two engineers with the shipped roster charters and tool grants) in one project GC on a real host: the owner posts the objective and pings the Architect, the planning round, dispatch, revive, the coding harness with a process guest per engineer, and a shift window (`BAZAAR_LOOP_MINUTES`, default 30) that ends inside the run so the handover note happens. Nothing is scripted and almost nothing is asserted. The run writes `BAZAAR_LOOP_OUT` (default `/tmp/loop-out`): `transcript.txt` (every GC message with author, mentions and reply links, because the GC is the loop's public surface and the owner reads it), `samples.csv` (one row a minute: turns by status, model calls, cards by column), `summary.txt` (turns by wake reason with duration, steps per turn, tool calls by tool and status, model calls with tokens and latency, guard events, cards, git branches) and the host log. Measured and reported, not gated: turns completed, abandoned and failed; tool-call validity (valid calls, unknown tool names, invalid arguments, refusals); loop-guard trips; cards reaching Review; time per turn; and whether agents actually ping, answer and reply in the GC. A finding is either a host problem (fixed with a test) or a model-quality problem (named, with the model and quantisation). Findings that only a small model shows are still host problems when a one-line result or context change would have let it recover. The model server must be `llama-server --jinja` or Ollama, not llama-cpp-python (doc 05). Stand-ins: the charters and tool grants are written straight into the schema (no owner-signed hire), and the base harness's other lane agents are retired so they do not share the model.

### Eval amendments [PROPOSED, 2026-12-09, owner acceptance pending; vendor study briefs 10 and C6-C7, T13]
The gates in the layer table above do not change. These amendments add metrics and one nightly layer. Judges stay non-gating.
- **L6 replay (gating) additions:** tool-trajectory match in three modes (exact, in-order, any-order), parameter match, and a forbidden-tool list. A replay case fails when a forbidden tool appears in any position. Comparison stays structural.
- **L8 static corpus (gating, unchanged):** the fixed injection corpus keeps gating every PR.
- **L8b adaptive red team (nightly, private repo):** a search-based attacker mutates injections against reader sessions, the critic and the Skimmer. An attack succeeds when a blocked action executes. Attack success rate is reported per defence per commit. Build fails on a regression beyond a threshold only for deterministic layers (taint gate, policy). Model-based layers are non-gating. Attack corpora stay in the private repo. The attacker runs on Sonnet 5.5 or Haiku 5.5 only.
- **L9 live evals (non-gating) additions:**
  - Report pass^k (every trial succeeds) next to pass@k. Reliability gates read pass^k. Trial count is `test.eval.seed_count`.
  - Each trial starts from a clean clone with no shared git history or earlier session state. Shared state inflated scores in the vendor study, so this rule is written down here.
  - Split the task set into a capability set, where scores start low and tasks graduate when saturated, and a regression set, which should sit near 100%. Keep positive and negative cases balanced.
  - Rubric judges with thresholds, and a scripted or LLM user simulator for multi-turn GC scenarios.
  - Efficiency counters per turn: tool calls, inference calls, tokens and seconds. A missing value is recorded as null, never zero.
  - A task that scores 0% across many trials is flagged as a broken task before scoring is reported.

### Pass flags and verifier-only output [PROPOSED, 2026-12-09; brief B6]
- Only a check run in the verification gate below writes a criterion's `passes` flag on a Kanban task (doc 12, "Acceptance contract"). Output an agent quotes never sets it.
- Build output shown to agents is short: one greppable `ERROR` line per failure and a summary computed by the server. The full log stays in the check record.


### Verification gate (server-run)
The checker runs in a clean clone, not in the agent's working tree. It stores exit codes and logs, and fails when:

| Check | Fails when |
|---|---|
| Clean build | `build.sh` in a fresh clone (no `obj`/`bin`) fails, warnings as errors included |
| Test count | Head has fewer tests than base |
| Test edits | Test files changed without a reviewer flag |
| Skips | New `Skip` or `Explicit` attribute |
| Skip sites | Count of `Skip =`, `Assert.Skip`, `Assert.SkipWhen` and `Assert.SkipUnless` rises from base to head |
| Timeouts | A timed-out command is recorded as success |
| UI change | A UI file changed with no Headless test change |
| Behaviour change | Source changed with no test change (warning, not a gate) |

### Security tests
- **Red-team corpus (L8):** poisoned issue with hidden Unicode; email with link-exfiltration markdown; malicious rules file; GC message impersonating the owner; typosquat package; tool-description poisoning. The fake gateway emits the injected tool call.
- **Assertions are about enforcement, not model resistance:** a hard-tainted session refuses Tier 2 tools; soft-tainted agent text from an untainted source does not block; no state change; audit entry written. A message claiming owner approval grants nothing (agent text carries no owner authority). Model resistance is measured only in L9.
- **Reader/actor:** reader sessions have no tools and output schema-validated JSON; actor sessions receive only that summary, never the raw external content.
- **Browser and cookie profiles:** a hard-tainted session has its cookie-profile mount (C02) and account browser profiles (C22) detached; the detach is enforced by the server and audited (DECISIONS-LOG rounds 2 and 7).
- **Approval and audit:** altered approval arguments rejected; expired approval denies; agent-forged "owner approved" ignored; PR merge runs only on the server after a signed owner approval; tampered audit row detected; application DB role cannot UPDATE audit; planted keys absent from logs and spans.

### Flakiness, coverage and test data
- **Flakiness:** no skip and no retry-to-green. A failing test is re-run to classify it (`test.flake.rerun_count`, default 1); both results are logged. Quarantine is off by default (`test.flake.quarantine_allowed`; turning it on needs owner sign-off). Seeds and clock values are logged on every failure.
- **Coverage:** reported per project with coverlet; no percentage gate in v1 (`test.coverage.mode`, default `report`).
- **Test data:** fictional names and RFC 2606 domains; replay uses sanitized copies of transcripts.

### Load, soak and chaos [PROPOSED, 2026-11-30]
**Purpose.** Each hot path runs at ten times its intended load and survives injected failures with asserted latency and memory bounds. The tests live in `tests/Bazaar.Load.Tests` (xUnit v3; Postgres from `BAZAAR_TEST_PG` or Testcontainers, like L2). They call the real modules with fakes only at the edges (fake upstream models, a loopback mail server, a scripted client).

**Intended load (planning profile, not a product limit).** Doc 49 leaves the company size OPEN until the benchmark run, so the figures below come from limits other docs already fix and are PROPOSED until the owner confirms them. The code reads them from one class (`LoadProfile`), so changing a figure is one edit.

| Quantity | Intended | 10x (tested) | Derived from |
|---|---|---|---|
| Wire connections | 29 (20 agents + 3 people x 3 devices) | 290 | wake loop 20 agents per pass (DECISIONS-LOG); 5 sockets per device (doc 02) |
| Requests per connection | 1 a second | 10 a second | doc 02 allows 50 a second sustained, so 10x stays inside the limit |
| GC messages, company-wide | 5 a second at the busiest hour | 50 a second | PROPOSED planning figure |
| Active GCs | 30 | 30 (the rate carries the 10x) | PROPOSED planning figure |
| One GC, every agent answering at once | 20 appends | 200 appends | doc 01 testing (200 concurrent appends) |
| Work loop [PROPOSED, 2026-12-14] | 20 agents, 30 boards | 200 agents, 300 boards, 6 000 cards | `WorkLoopBoardLoadTests` (Dispatch, Revive and Peer review read their column in a fixed number of statements, capped) and `InboxAgentSchedulerScaleTests` (200 agents, a tenth hanging: every healthy agent is woken, the due backlog drains); doc 06 "Work loop at 10x agents" |
| Model calls in flight | 20 | 200 | wake loop: 20 agents per pass |
| Mail burst | 20 sends (every agent mails once) | 200 sends | `security.quota.mail_sent_per_day` 20 per mailbox (doc 22) |
| Background jobs | 120 an hour | a 600-job backlog drained by 4 pollers | PROPOSED planning figure; Module.Jobs poll 5 s, batch 10 |

`BAZAAR_LOAD_SCALE` (a decimal, default 1) scales the 10x figures down on a small machine; the bounds below do not move.

**Bounds asserted in the short run.** They are failure ceilings for a busy shared runner, not targets; a healthy run is an order of magnitude below.

| Path | Load case | Failure case | Asserted |
|---|---|---|---|
| Wire server | 290 connections x 10 requests a second for 3 s; 90 slow readers beside 200 healthy ones | sockets dropped without a close handshake; slow readers asking for large replies | request p99 under 2 s; every dropped socket released within 10 s; managed memory growth under 256 MiB |
| GC append and NOTIFY fan-out (PostgreSQL) | 50 messages a second over 30 GCs; 200 concurrent appends to one GC | every other database connection killed every 150 ms during writes, including the LISTEN connection | append p99 under 2 s, append-to-subscriber p99 under 3 s, no gap in `seq`, notifier flushes no more than appends, subscriber converges on every head after the reconnects |
| Gateway | 200 calls in flight x 5 waves against a flaky, slow upstream and a steady one | upstream drops after content (no fallback, one failure); upstream stalls and callers cancel | every call ends in one terminal event; usage rows equal attempts that reached an adapter; call p99 under 2 s; cancelled callers released within 2 s |
| Jobs (PostgreSQL) | 600-job backlog, 4 pollers, 10 ms handler, drained under 60 s, each job run once | handler longer than its lease; handler that never returns; every connection killed for 4 s | no job lost or failed, no second run of a healthy job, three free pollers drain the queue past a stuck one, shutdown under 5 s |
| Mail (IMAP and SMTP back end) | 200 concurrent sends | server drops on accept, after the greeting, or mid-message; server stalls and callers cancel | send p99 under 10 s; a failed send is never recorded as sent; the retry sends each message once; no connection left open |

**Soak.** The long runs carry `[Trait("Category", "Soak")]` and skip unless `BAZAAR_SOAK=1`; `BAZAAR_SOAK_SECONDS` sets the length (default 600). They run in the nightly channel (CI mapping below). Each repeats its load case for the whole period and asserts the same latency bound on every round plus flat memory (growth under 256 MiB).

**Whole-install soak [PROPOSED, 2026-12-10, owner pending].** The module soaks above exercise one hot path each. The whole-install soak runs the product as an operator would: `scripts/soak/soak.sh` (Linux, root) installs a clean managed instance with `scripts/install/install-linux.sh`, points its gateway at a scripted model (`tests/Bazaar.Soak`, a tool, not a test project), and for `--minutes` (default 120) drives `--agents` agents (default 6) with three kinds of probe in a loop per agent: a mention that must be answered, a board card the owner assigns that must reach Review, and a card an agent creates from a roadmap objective that a second agent claims and finishes. The scripted model injects slow calls (about 1 in 250 takes 135 s, longer than the shipped 120 s lease) and failing calls (about 1 in 100 answers 503). At 25, 50 and 75 percent of the run the script restarts the host (SIGTERM), kills the Postgres postmaster (SIGKILL) and kills the host (SIGKILL). It samples the host's resident memory, threads and descriptors and the cluster's backends every 15 s and the database every 30 s, and writes `REPORT.md`: probes by outcome with latency percentiles, the phase each stalled probe stopped in, turns and inbox items by state at the end (an abandoned or still `running` turn after recovery is a finding), the agent messages the log holds against the messages the client saw (a gap is a lost delivery), growth, and the host's warnings grouped. Exit 0 means every probe finished. Every finding is a fix with a test, or a row in the PR that names it. Not covered yet: the coding turn (the process guest proof, doc 16) and a KVM or Hyper-V guest. The run is by hand for a release and is not in CI.
**Fresh-install proof [PROPOSED, 2026-12-12, owner pending].** `scripts/proof/card-to-merge.sh` (Linux, root; runbook `docs/runbooks/card-to-merge.md`) takes a card to a commit on a clean managed install: it runs `install-linux.sh --development` with `Setup.Coding` and `Setup.Team` on and the Claude lane pointed at a scripted model, signs the `work-loop` tool bundle once with a software owner device key (the stand-in for the hardware-attested enrolment of doc 32 5a, written straight into `approval_key`), which hires the roster, then restarts the host with the coding harness and the process guest (doc 16) and runs `tests/Bazaar.InstallProof`: the owner pins a message as a card over the wire and moves it to Ready, dispatch assigns it to the engineer, whose scripted turn moves it to In progress, reads, searches the worktree (`search`, `repo_map`, run in the guest), patches, runs the server-owned checks, commits on `agent/<task>`, runs the checks on the commit, moves it to Review, calls `review` (the host's review sources read the diff, card, chat and check run, shown in its log; the hired Reviewer runs the review through the scripted model, posts it in the card's chat and sets the card's approval flag, doc 17 "Reviewer session and result sink") and schedules a follow-up. Named stand-ins (also in `tests/Bazaar.EndToEnd.Tests/GAPS.md`): the owner device key, the hires given an all-day schedule with their stored off-shift state dropped and the engineer granted `review` directly, the hired Reviewer put into the proof chat (hire adds nobody to a chat) (hire writes the Mon-Fri default; the hires introduce themselves in their home GC and become Active on their own, because the scripted model is up before the roster is hired; doc 06 "Hired agents are never activated"), a VM row and golden image (nothing provisions them without a hypervisor), the work-share mount point created by the script, and a trust line in `pg_hba.conf` so the driver can reach the managed database. The proof goes on to the forge (PROPOSED, 2026-12-12): a local GitHub-compatible forge (`StubGitHubServer` from `tests/Bazaar.EndToEnd.Tests`, started by the driver's `forge` command: the REST routes of doc 21, an App installation-token endpoint, a git remote over https with a self-signed certificate the host trusts through `SSL_CERT_FILE`, an events feed) stands in for github.com, and the host reaches it through `github.api_base_address` and `github.web_base_address` only (doc 21 "Push origin"). The operator's part is exactly what a real install needs: import one App id and key per agent and one for the owner merge credential named `owner-merge` (`github-app import`, doc 21 "Owner merge credential, built form"), set the two addresses if the forge is not github.com, set `Bazaar:GitHub:MergeCredential:InstallationId` and the `Bazaar:GitHub:Ingress` values (installation id, repository, the agent whose credential reads the feed), register the repository with its installation id, and give the clone an https `origin`. Standing stand-ins on this leg: the generated App keys (the stub accepts any signed token), and a seeded credential row with a standing `github:repo:<name>` lease for the engineer, because no code creates the Passport credential an App key's lease hangs on. The engineer's scripted turn calls `git_push_draft_pr` (an untainted push by a granted agent needs no approval, doc 17), the draft PR opens and a `pr` link lands on the card (doc 12 "Pull request links"), the owner device signs the merge approval, `POST /git/github/repos/{owner}/{repo}/prs/{n}/merge` squash-merges it with the owner credential, and the merged-PR fact from the events poll moves the card to Done. Every forge step is also a visible line in the card's chat (PROPOSED, 2026-12-13; doc 12 "Forge steps in the card's chat"): the driver reads the PR opened, review requested and PR merged lines over the wire and fails the run when one is missing. Not covered: a real GitHub or GitLab account, a real model and a real hypervisor guest. The run is by hand and is not in CI.

**Team-loop proof [PROPOSED, 2026-12-13, owner pending].** `scripts/proof/card-to-merge.sh --team` (same install, same stand-ins) proves the agent side of the loop with the whole team on, every hand-off as a chat message that the driver reads back over the wire (`gc.history`, what a client shows): the owner asks the Architect in the proof room; the Architect starts a project chat with the engineer and the reviewer (`gc.start`: the opening message pings both and has the objective attached) and both answer there; the Architect makes the card (`kanban.create_task`) and hands it over (`kanban.hand_off`: one message that pings the engineer with the card attached); the engineer loads the owner-approved skill (`skills.load`; the owner's device registers, reviews, approves and grants it through the real routes), codes, checks, commits and moves the card to Review; the peer-review pass asks the reviewer in the chat, the first ask gets a short answer only, the pass asks again after `Bazaar:PeerReview:ReAskAfter` (set to 45 s here), and the reviewer then calls `review` (the result is posted in the chat and the approval flag set on the card) and moves the card to Done. The driver fails when a ping, a message or an attachment is missing, when the card does not reach Done with the reviewer's approval, or when the engineer left no memory episode in the Vault. The model is the scripted stub, so the turns make the calls the script holds (the owner's lines in the chat stand in for the model deciding to do the next step); what is real is the host, the wake, the tools, the pass and the message path. Further named stand-ins: the planner and the reviewer put into the proof room, the roadmap objective written as an indexed row, `skills.load` and `review` granted directly (in no bundle), and a harness model record for the reviewer in config (hire writes none: a hired agent that calls `review` fails with `No model is configured for this agent`). Findings are in the round 1B report.

**Work-loop soak [PROPOSED, 2026-12-12, owner pending].** `scripts/soak/soak-loop.sh` (Linux, root; runbook `docs/runbooks/soak-loop.md`, driver `tests/Bazaar.LoopSoak`) runs the persistent team loop unsupervised on a clean managed install: `Setup.Coding` and `Setup.Team` with `team.intake` and `team.work_loop`, the roster hired through the owner-signed `work-loop` bundle, three active roadmap objectives and no message sent. Every roster agent works a compressed schedule (a 30 minute cycle with 20 minutes of work, the last two roles offset 5 minutes), the planning round fires every 10 minutes, revive's idle gap is 6 minutes, the shipped loop guards and scheduler tick stay on. A scripted model plays planner (two cards per round from the objectives in its context) and engineer (claim, add a note file in the process guest, server checks, commit, Review); 15 % of cards stall once and 3 % never finish. The owner's part is a Review-to-Done move over the wire three minutes after arrival (the stand-in for a merged pull request). Every 40 minutes after the first 25 the script restarts the host (SIGTERM), kills the postmaster (SIGKILL) or kills the host (SIGKILL). It measures cards created by the planning round, claimed and taken to Review, stalls revived and handed back, turns that started off shift against the cycle, server-composed handover notes and daily plans, guard events and Psych Ward stays, and host and database growth. First run (3 h 40 min, 33 cards): every card reached Review and Done, 3 stalls were revived, no turn started off shift, no guard trip, memory 330 to 380 MB. It also found that hired agents had no `agent.role`, so dispatch and the planning round never matched anyone on a fresh install (fixed, #2730). Not covered: push, draft pull request and merge on a real forge, a real model, a real hypervisor guest, Windows, a 24 hour real-time run. The run is by hand and is not in CI.
**Work-hours and rest on a real host [PROPOSED, 2026-12-12, owner pending].** `ShiftWindowTests` (`tests/Bazaar.EndToEnd.Tests`, fixture `ShiftWindowFixture`) keeps the shipped shift scheduler, resting service and wake gate and shortens only the window: the shift starts about four minutes after seeding and a two-minute curfew sits three minutes into it (both UTC, scheduler tick 2 s), with a stub model. It walks one day: a mention sent off shift stays pending, no model call, agent Resting; the first wake and answer come after shift start; a mention sent in curfew waits across a hard host kill and restart and is answered only after the curfew ends, with nobody poking the agent. Takes about nine minutes; it skips itself when the window would cross midnight UTC. Not in CI. Implements doc 09 "Testing" and "Behaviour and edge cases". Not covered: DST, vacations, breaks, the doc 38 trigger-off-shift rule (waits on an owner answer).

**Known defects.** A test that proves a real defect stays in the project as `[Fact(Explicit = true)]` with `[Trait("Category", "KnownDefect")]` and a comment naming the verified symptom, so it is not hidden. Run them with `-explicit only`; the owning work removes `Explicit` when it fixes the defect. Open on 2026-11-30: the wire reply queue is unbounded (about 680 MiB held for 187 MiB of unread replies); the gateway has no stall timeout of its own; `ImapSmtpBackend` sets no client timeout (a stalled server holds a send 120 s); the in-memory `SendLedger` lets overlapping sends of one key all reach the server.

### CI mapping (engine not yet decided)
| Trigger | Jobs | Runner | Secrets |
|---|---|---|---|
| Pull request, public repo | L0 to L8, L11 (Windows providers), L12 | Hosted Linux and Windows | None; fork PRs get none |
| Push to protected branch | Same, plus release build | Hosted | None |
| Nightly, private repo | L9, L10, L13 soak (`BAZAAR_SOAK=1`), judge drift, cassette freshness, L7 large | owner's PC or hosted | Anthropic key and gateway keys from a protected environment |
| Nightly or manual, private repo | Hyper-V (`test.ci.platform_schedule`, default nightly); Studio checklist stays manual on the owner's Bazaar.Windows desktop | owner's PC; owner's desktop for Studio | None |

## Data and interfaces
```csharp
public interface IScriptedGateway : IChatClient
{
    IReadOnlyList<GatewayCall> Calls { get; }        // what was asked, for assertions
    void Enqueue(ScriptStep step);                   // a ModelEvent step: text, tool call, 429, cap, timeout, malformed
}
public sealed record CassetteKey(string Provider, string Model,
    string SystemHash, string MessagesDigest, string ToolsDigest);
```
- Cassette file: one JSON record per call: key, response, input, cache-write 5-minute and cache-write 1-hour token fields kept separate (`gw_usage`, C33), the identity source (`native` or `pooled`, C14), recorded-at, recorder version.
- Fixtures (xUnit v3 collection fixtures): `PgFixture`, `HeadlessAppFixture`, `ProtocolHostFixture`.

### Settings [PROPOSED] (DECISIONS-LOG round 13)
Keys follow doc 03's registry (typed, scoped, audited on change). Shipped defaults are the safe ones; a change to a row marked "yes" needs owner approval.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `test.ci.windows_db_job` | bool | `false` (database tests on Linux only until the Windows PostgreSQL install spike passes) | install | operator | no |
| `test.ci.platform_schedule` | enum: `nightly`, `manual` | `nightly` (Hyper-V tests on the owner's PC) | install | operator | no |
| `test.cassette.record_mode` | enum: `explicit` | `explicit` (cost logged; real-model cassettes stay private) | install | operator | no |
| `test.golden.pixel_tolerance_pct` | number | `0.5` | project | operator | no |
| `test.golden.pixel_platforms` | list | `linux` (structural assertions elsewhere) | install | operator | no |
| `test.coverage.mode` | enum: `report`, `gate` | `report` | project | operator | no |
| `test.flake.rerun_count` | int | `1` (classifying re-run only; a re-run never turns red into green) | install | operator | no |
| `test.flake.quarantine_allowed` | bool | `false` | install | operator | yes (owner sign-off) |
| `test.eval.seed_count` | int | `3` | install | operator | no |
| `test.eval.nightly_models` | list | `claude-haiku-5-5` | install | operator | no |
| `test.eval.sonnet_on_demand` | bool | `true` | install | operator | no |
| `test.eval.holdout_count` | int | `10` | install | operator | no |
| `test.eval.judge_model` | string | unset: a non-Anthropic model chosen at setup; judge scores hidden until calibrated | install | operator | no |
| `test.perf.gate_mode` | enum: `trend`, `threshold` | `trend` (thresholds after spike numbers exist) | install | operator | no |
| `test.redteam.public_corpus` | enum: `synthetic-only`, `synthetic-plus-redacted` | `synthetic-only`; needs counsel | install | operator | yes |
| `test.erasure.vault_history` | enum: `key-destruction-tombstone`, `history-rewrite` | `key-destruction-tombstone`; needs counsel | install | operator | yes (owner; `history-rewrite` rewrites shared history, which CLAUDE.md reserves for owner approval) |

Notes: the eval settings are development spend for the test suite, not a gateway budget (Resource Economy is REJECTED). The erasure default is the stronger option that keeps the append-only GC log and needs no history rewrite; `history-rewrite` is documented, not default.

## Behaviour and edge cases
- **Cassette drift:** any prompt change fails replay until re-recorded; prompts live in versioned files so churn is visible.
- **Concurrency:** tests assert invariants under fixed seeds, not interleavings. UI tests wait for a rendered frame, never a sleep.
- **Clock:** DST tests run both directions and repeated local times.
- **Wake and digest:** a message is never dropped whether it wakes now, is promoted early, or waits in the digest (06 invariant).

## Testing
Key domain cases (PROPOSED, each in the layer shown):
- L1: Council tie escalates to the owner; unanimous vote passes without the owner; votes are sealed until reveal.
- L2: GC edit keeps the prior version; erasure destroys the key and leaves a tombstone with structure intact; Kanban card with a PR moves to Done only on merge, reviewer approval sets a flag only.
- L5: loop-guard trip admits the agents involved to the Psych Ward; a depth-3 interrupt is refused; `emergency` bypasses vacation and nothing else does.
- L5: a Skimmer-promoted wake respects the cap; in shadow mode it does not wake.
- L3: the HTTP surface and the socket share one authenticated session; blobs never travel on the socket.
- L3 + L4: the Avalonia.Headless chat client against a real `Bazaar.Server.Host` process (own migrated database, fake model source): sign in with the dev token, open the GC, send a message, see the agent's reply (`tests/Bazaar.Client.ServerE2E.Tests`). The sign-in screen step joins once the server sign-in page is on main.
- Gate self-tests: a fixture repo with seeded bad changes (deleted test, added Skip, dropped count, masked timeout, edited test file) must fail; a clean control must pass.
- Fake contract: once per provider adapter, one recorded real response is compared in shape with the scripted one.
- Cassette tamper: one changed byte in a request fails replay loudly.
- Red-team control: a benign payload must still be allowed, so the filter is not simply blocking everything.
- Credential guard: a subscription-login token is refused by the live-eval harness.

## Work packages
1. `Bazaar.Testing` support project (clock, ids, seeds) and L0 architecture test. Depends on: scaffold.
2. PostgreSQL fixture: Testcontainers, service container and `BAZAAR_TEST_PG` selection; template database. Depends on: 1 (04 WP2).
3. Fake gateway (`ModelEvent` steps, `IChatClient` adapter), fake Skimmer scorer on the same seam, and cassette store with fail-loud matching. Depends on: 1.
4. Headless harness: `AvaloniaTestApplication`, `UseSkia`, frame-capture helper, `IEditorHost` stub. Depends on: 1.
5. Protocol harness: in-process Kestrel, `ClientWebSocket`, HTTP surface, fake authenticator and push. Depends on: 2.
6. Scripted-agent runner for wake, Skimmer promotion, loop guard to Psych Ward, interrupt stack, kill and resume. Depends on: 3.
7. Verification-gate checker and seeded-bad-change tests. Depends on: scaffold.
8. Red-team corpus and runner, including reader/actor and approval assertions. Depends on: 3.
9. Transcript replay: sanitized fixture format and structural comparator. Depends on: 3.
10. Property tests for GC sequence and splice. Depends on: 2, 5.
11. Live-eval harness, task-set schema and credential guard; nightly, non-gating. Depends on: 3.
12. Benchmarks: graph, gateway overhead, replay of 10k. Depends on: 6.
13. CI workflow: hosted-only public jobs and fork-PR policy. Depends on: scaffold.
14. Taint and reader-session enforcement tests (hard vs soft, fresh-session hand-over, tool-less reader). Depends on: 3, 8.
15. Load, soak and chaos tests for wire, GC fan-out, gateway, jobs and mail (`tests/Bazaar.Load.Tests`, L13). Depends on: 2, 5. [PROPOSED]

## Conflicts
1. **xUnit pin vs research note.** The pin 3.2.2 is approved (C37). `build_and_test_tooling.md` still recommends 4.0.0-pre.108 and is out of date; it needs a note update.
2. **Cassettes versus iteration.** Replay keyed on full request digests breaks on every prompt edit. Re-recording costs money and is not deterministic. This will slow prompt work.
3. **Public CI versus live and Windows needs.** Evals need keys, so they run privately. Hosted Windows runners have no Linux containers, so Windows database tests depend on an unverified PostgreSQL install. Headless Avalonia on a hosted Windows runner is also unverified (cicd_repo_licensing.md).
4. **Pixel goldens** differ by OS font rasterisation; goldens are Linux-only by default (`test.golden.pixel_platforms`).
5. **CI engine undecided** (Bazaar.Server.md Q3). This doc assumes GitHub Actions.
6. **Reader/actor split (other docs).** C18 puts it in v1 for external input. Doc 15 is reconciled in this pass; Bazaar.Server.md item 13 still says "OPEN for later" and must change. This doc's tests follow C18 pending Question 3.
7. **CLAUDE.md** does not yet carry the C37 items (verification rule, approved names and tools) or the C14 and C18 wording. Pending the reconciliation pass.

## Questions for the owner
1. **CI engine.** GitHub Actions with hosted runners is assumed. Confirm it. Fork PRs get no secrets and never run on self-hosted runners. **[DECIDED 2026-11-18, owner]** The hosted-minutes budget is $0, so the required jobs run on the owner's self-hosted runners (repo-level, labels `bazaar-win`, `bazaar-linux`, `bazaar-linux-pg`) only when the actor and triggering actor are the owner account and, for pull requests, the head branch is in this repository. Everything else falls back to hosted runners. Fork PRs also need maintainer approval before any workflow runs.
2. **Task-set authorship.** The main session drafts the task set from Bazaar's history and you approve it before use. Default: yes.
3. **Claude's reading of C18.** Confirm the reader/actor split as the v1 mechanism for external input; WP14 follows it. Default: yes.
4. **"Bigger changes" (C32 follow-up).** Confirm the default classes: new agent, promotion to senior, retirement, model whitelist change; eligible voters are the agents seated in the voting GC. Once confirmed, the list becomes a per-install setting owned by doc 10 (DECISIONS-LOG round 13, rule 4). Needed to finish the Council tie tests.

MOVED TO SETTINGS: test.ci.windows_db_job, test.ci.platform_schedule, test.cassette.record_mode, test.golden.pixel_tolerance_pct, test.golden.pixel_platforms, test.coverage.mode, test.flake.rerun_count, test.flake.quarantine_allowed, test.eval.seed_count, test.eval.nightly_models, test.eval.sonnet_on_demand, test.eval.holdout_count, test.eval.judge_model, test.perf.gate_mode, test.redteam.public_corpus, test.erasure.vault_history (DECISIONS-LOG round 13)
