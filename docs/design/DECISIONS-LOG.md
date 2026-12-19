# Design decisions log

Owner answers to the cross-cutting conflicts in `CONFLICT-REGISTER.md`, in the order given. Each entry says what must change in the design docs; a reconciliation pass applies them. Status: **RESOLVED** (owner decided) or **FOLLOW-UP** (a detail still needs an answer).

**Rule (added 2026-11-30 at the coordinator's request, pending owner confirmation).** A coordinator or agent may never change, mark as owner-approved, or supersede an item marked DECIDED. Only the owner can. Proposed changes go in as PROPOSED with the owner's name pending.

## Round 1 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C03 VM topology | **RESOLVED** (earlier, owner 2026-10-24): every agent gets a Windows VM and a Linux VM. Spike S8 is for sizing only. | CLAUDE.md "Agent VMs" line already says so. Doc 16 Q13 and 35 Q4 follow it. |
| C09 GC log shape | **RESOLVED**: separate `gc_event` + `gc_message` + `gc_message_version` tables (doc 04's model), full copy per version. | Docs 01, 02, 15 and 22 must be redrafted to this model (they assumed one `entry` table with edits as entries). Trust columns and external-mail kinds need a home in 04's tables. |
| C10 Partitioning | **RESOLVED**: hash partitions from day 1 (by `gc_id`). | Doc 04 and Server.md §3 updated (no monthly partitioning). **FOLLOW-UP:** the partition count must be chosen before the first migration; restore policy (sequence floor + recovery entry, doc 33) is still PROPOSED, not yet confirmed. |
| C04 Runtime table ownership | **RESOLVED**: doc 06 owns agent, turn, step, lease and `inbox_item`; 07 owns Soul versions; 09 owns schedule and availability; 05 owns quota and model policy; 23 owns activity. Others add kinds, not tables. | Docs 03, 04, 07, 09, 13, 23, 24 drop their duplicate definitions. |
| C07 Pub/sub | **RESOLVED**: Postgres NOTIFY for GC fan-out; Valkey (Linux) / Garnet (Windows) for cache and presence. | Garnet stays in the first Windows host's dependencies, so spike S2 (StackExchange.Redis compatibility and persistence on Windows) gates the presence/cache work. Docs 02/03/04 keep NOTIFY for GCs; 11 and 23 may use the cache provider. |

## Round 2 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C01 Erasure | **RESOLVED**: personal fields are stored as per-person encrypted payloads from day 1; erasure destroys the key and appends a tombstone; structure, authorship and timestamps stay. Legal sufficiency still needs counsel. | The first migration (doc 04) needs a key table and encryptable `body`/personal fields; docs 01, 06, 08, 10, 22, 26, 32, 33 adopt it. Backup retention must equal the erasure window (doc 33). |
| C02 Mounted folder | **RESOLVED**: the per-agent folder holds metadata **plus a session-cookie profile**, detached automatically when the session is hard-tainted (doc 15's design). | This overrides the research and the recommended option (metadata only), so the owner has accepted the cookie-profile risk. Doc 14 changes: cookies are mountable, not only brokered; canary credentials and a separate share and OS account per agent (doc 15) become required. Doc 16 Q2's second share stays an explicit exception. |
| C05 Secret custody | **RESOLVED**: the Identity Service holds provider keys and GitHub App keys from the start; one server-side `ISecretStore` owned by doc 14; git pushes run host-side so tokens never enter a VM. | Docs 03 and 05 reduce their resolvers to bootstrap (KEK and database credential); 17 and 21 change pushes to host-side; 27 renames its client-side store interface. Windows KEK custody vs new-host recovery (doc 33 C1) is still open. |
| C06 Taint scope | **RESOLVED**: external content taints hard; agent text taints softly and propagates only from a tainted source session; Tier 2 actions are gated on hard taint; a fresh-session path with an approved summary exists. | Docs 12, 14, 15, 17, 21, 22, 36 align to this. Doc 36's "autonomous reply" still cannot work in the session that read the thread; a fresh-session reply path is needed. |

## Round 3 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C08 Waking | **RESOLVED**: an unmentioned message may wake an agent immediately when the Skimmer Bouncer scores it high, under a cap (doc 13's design). | Doc 06's rule "nothing else wakes an agent" changes: wake reasons gain "Skimmer-promoted". Doc 13 still starts every agent in shadow mode and promotes only after its miss rate is measured on labelled transcripts (13's gates), so the scored wake ships after that evidence. One digest, one table, one cadence (C04 gives 06 ownership). |
| C11 Thinking GCs | **RESOLVED**: a Thinking GC nested under each GC the agent works in (doc 01's model). Visibility: you always read; peers read on request; never injected into another agent's context; vote reasoning withheld until the reveal. | Doc 06's "each agent has one Thinking GC" changes to nested ones; 25 and 26 keep not publishing Thinking text. The Council exception stays. |
| C12 Git engine | **RESOLVED**: spike S23 first; LibGit2Sharp stays decided unless the spike shows it cannot do worktrees/merges/concurrency; hide the engine behind one `IGitProvider`. | Docs 17, 18, 21 adopt `IGitProvider`; CLI use is an alternative implementation, not the default. |
| C13 Fork-and-PR | **RESOLVED**: keep as decided (owner accepts the risk) even though GitHub's docs say the App must be installed on the source repo. | Doc 21 builds the flow as decided. Recorded for later: spike S22 is still the cheap way to find out whether it works; if the GitHub API refuses, the feature degrades to installed repos only. |

## Round 4 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C14 Claude lane | **RESOLVED**: the Claude member uses **both** the owner's Anthropic API key and the free tokens from FreeLLMAPI, by availability. | Supersedes "Anthropic API keys only" in CLAUDE.md. Caveats recorded, not re-asked: FreeLLMAPI maps Claude names to its own free pool and documents no pass-through of an operator's key, and its "Claude Code tiers" routing may involve subscription logins, which Anthropic's terms forbid to route; subscription (Pro/Max) logins stay off every route. Doc 05 keeps the `identity: native | pooled` label so usage and cost records show which source served each call. Docs 05, 07, 09, 35 adopt both-sources; Server.md item 11 and Bazaar.md §3 wording agree. |
| C17 Compute rule | **RESOLVED**: ratify the listed client-side exceptions: NPU inference (summaries, voice cleanup, prompt rewrite), the human's local terminal, the Roblox Studio bridge relay, and syncing the viewed branch to a local folder. Layout stays server-side. | Add the exceptions to CLAUDE.md and Bazaar.Server.md §1. Doc 19 stays server-side layout; docs 20, 28, 31 reference the ratified list. |
| C31 Terminal | **RESOLVED**: Bazaar.Server and Bazaar.Windows are completely separate apps. The server gives agents their own terminals inside their VMs (streamed by the server); Bazaar.Windows' terminal is a built-in replacement for Windows Terminal running locally. | Docs 17 and 30 separate the two; doc 28 owns the local terminal and the default-terminal role; doc 30's "terminal location" question is answered. |
| C23 Distribution | **RESOLVED**: OSI-only signed build: no paid Avalonia components, Postgres full-text search on Windows, free OSS signing route. | Docs 28, 30, 18: no Accelerate/Pro controls in the public build; signing route is SignPath; the Monaco hosting spike (C26) must use a free route or the HWND fallback. |

## Round 5 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C26 Monaco hosting | **RESOLVED**: spike first with free routes only. If it does not work, the project may move off Avalonia to another open-source, modern, performant UI platform; if no .NET option exists, the owner is willing to migrate (language/platform) rather than ship a compromised client. | The Monaco-in-WebView spike becomes a GATE for the Avalonia decision as a whole, not just a Windows detail. A contingency survey of alternatives is in `docs/research/notes/Bazaar UI framework contingency/`. Docs 27, 28, 29, 30 note the gate; CLAUDE.md's "Clients: Avalonia" is DECIDED but conditional on this spike. |
| C27 Fold layout | **RESOLVED**: the server sends layout variants for all postures; the client switches locally with no round trip and caches the last profile for offline cold start. | Docs 02 and 29 align (doc 29's "phone arranges panes itself" is dropped); doc 27 owns the offline fallback shell. |
| C41 Push content | **RESOLVED**: bare wake hint, no chat id or sequence number; three wake kinds plus opt-in quota alerts; content is fetched over the authenticated connection. | Docs 02, 29 and 32 use the bare payload. |
| Remaining entries | **FOLLOW-UP**: the owner chose to walk through them in groups (C15, C16, C18-C22, C24, C25, C28-C30, C32-C36, C37-C45). | Continuing in groups of four. |

## Round 6 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C15 Aux transport | **RESOLVED**: WebSocket for realtime plus authenticated HTTP for blobs, search and pairing, specified in doc 02. | Doc 02 owns the HTTP surface; docs 18, 19, 20, 22, 26, 29, 32 reference it. |
| C16 Schema ownership | **RESOLVED**: each area's design doc owns its tables; doc 04 keeps conventions and core tables. | Doc 04 trims duplicates; the owner docs are canonical for their tables (C04 sets the runtime tables). |
| C18 Reader/actor | **RESOLVED (owner statement)**: agents must function as workers completely independently, with no human input, for the daily workflow; PRs and similar outward steps are a separate issue. **Claude's interpretation, to confirm:** the reader/actor split is the mechanism that makes this possible, so it ships in v1 for external input (email, issues, web, forums): reader sessions read untrusted content and hand over summaries; actor sessions never read external content directly and so are not tainted by it; the approval gate (C06) applies to outward high-impact actions (posting, sending, spending, repo push/merge), not to routine internal work. | Docs 15, 22, 36, 17, 12 change: the "approve everything after an external read" fallback is dropped; doc 15 designs the reader-session primitive and its hand-over format; docs 22 and 36 route inbound email and community content through reader sessions. The PR/merge approval path is designed separately (doc 21). |
| C19 GC types | **RESOLVED**: a GC type registry table with the v1 types seeded (new types are rows, not code changes). | Doc 01 defines the registry; docs 26 (ward, sandbox, brainstorm, sidewalk), 21 (PR), 01 (project, DM, thinking) register their types. |

## Round 7 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C20 Trust model | **RESOLVED**: two scales with clear roles: doc 15's enum for provenance (where content came from), doc 08's T0-T3 for memory promotion tiers; mapped at the boundary. | Docs 08 and 15 each state the mapping; the other docs use the term for their role. |
| C21 Approval tiers | **RESOLVED**: doc 15's ladder with doc 36's stricter community defaults (new posts, accounts and outreach need approval); operators can change thresholds. | Docs 14 and 36 conform to 15's tier names. |
| C24 Decision records | **RESOLVED**: `decisions/NNNN-slug.md` in the Vault, written only through the single `VaultWriter`. | Docs 10 and 18 conform; the Council service asks VaultWriter. |
| C22 Browser environment | **RESOLVED (owner correction)**: the browser is a full Chromium (like Claude's and Copilot's) and is one of the Passport's first customers: logged-in sessions are a core use. The register's "Passport-free" wording was wrong as a blanket rule. **Design direction:** two browser profiles in a full Chromium: (1) an anonymous profile for reading arbitrary web pages, with no credentials (this is the reader side of C18); (2) account profiles for allowlisted sites, using the Passport (the session-cookie profile allowed in C02, broker-injected tokens), detached when the session is hard-tainted. A third VM is added only if a spike shows it is needed; the default is profiles inside the agent's existing VMs. | Docs 14, 15, 16, 17, 22, 36 change: the browser is a Passport consumer, not a Passport-free island. Doc 16 Q about a third VM becomes "only if needed". A spike should confirm Chromium headed/headless in the VM pair and the profile isolation. |

## UI framework contingency (research note, 2026-10-25)

`docs/research/notes/Bazaar UI framework contingency/ui_framework_alternatives.md`: Monaco is explicitly unsupported on mobile (its own FAQ), so the Android client cannot depend on Monaco under any framework (diffs and editing on the phone need a native surface); no free, verified route puts Monaco in an Avalonia WebView; Avalonia's pricing page and its Accelerate docs conflict about whether a WebView control is free (needs a written answer from Avalonia); within .NET the most mature WebView host is MAUI Blazor Hybrid (no official Linux desktop target); Tauri hosts Monaco reliably on Windows and Linux but needs a "no web client" ruling; AvaloniaEdit is the native-editor fallback. Recommended spike order: Windows WebView2 Monaco, then Linux WebKitGTK, then a native Android surface, then AvaloniaEdit.

## Round 8 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C25 Owner merge | **RESOLVED (owner statement)**: Bazaar.Windows and Bazaar.Android contain a full replacement of GitHub's UI, so managing PRs and merging all happen inside the apps. The server performs the merge on the owner's signed approval from a client. **FOLLOW-UP:** the credential used (the owner's linked GitHub credential vs a dedicated owner GitHub App with merge rights; the App avoids storing a personal token). | Docs 21, 28, 29 specify the in-app PR review and merge flow and the squash-merge `Signed-off-by` line; doc 14 holds the credential. |
| C28 Done meaning | **RESOLVED**: for a card tied to a PR, Done = the PR is merged; reviewer approval is a visible flag. | Doc 12 changes (it used reviewer approval as Done). |
| C29 Model seam | **RESOLVED**: Bazaar's `ModelEvent` types are the seam, with an `IChatClient` adapter shipped in v1. | Docs 05, 06 conform; the adapter lets Microsoft libraries plug in. |
| C30 Ingress | **RESOLVED**: the home host accepts no inbound connections by default: it polls GitHub and mail providers; a tunnel or overlay is optional for real-time webhooks. | Docs 21, 22, 32 default to pull/poll; the Cloudflare Worker-posts-to-home design in the email note is an optional upgrade. |

## Round 9 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C32 Promotion and role management | **RESOLVED (owner statement)**: members, roles and similar are managed entirely by the group, even with no human present. Bigger changes need a vote from the boss only when the team vote is not already perfect (unanimous) or is tied. **FOLLOW-UP:** define "bigger changes" (candidates: new agent, promotion to senior, retirement, changing a model whitelist) and who counts as an eligible voter for "perfect". | Docs 07, 10, 11, 24: promotions, hiring (Talent Pool) and retirement run as Council votes; a unanimous vote passes without the owner; split or tied votes on bigger changes escalate to the owner. Doc 11's weights feed the debate, not an owner approval step. |
| C33 Usage table | **RESOLVED**: one gateway-owned `gw_usage` table with 5-minute and 1-hour cache-write columns; `usage_record` is dropped. | Docs 04, 05, 23. |
| C34 Loop guard trip | **RESOLVED**: the agents involved go to the Psych Ward on any trip (no separate 15-minute break). | Doc 26 stands; docs 06, 09 and 15 drop their own "mandatory walk" definitions in favour of the ward. |
| C35 Interrupts | **RESOLVED**: doc 24's per-agent interrupt stack (depth 2); an owner interrupt bypasses vacation only when tagged `emergency`. | Doc 06's flat `Interrupt` is replaced by doc 24's push contract; doc 09 adopts the `emergency` tag. |

## Round 10 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C36 Shared defaults | **RESOLVED**: one quota/limits table in doc 15 holds shared defaults; each subsystem doc owns its own specific limits. | Docs 02, 05, 06, 13, 22, 32, 36 reference doc 15's table for shared limits. |
| C37 CLAUDE.md gaps | **RESOLVED**: approve adding the new project names, tools and the verification rule as DECIDED: the server runs clean builds and tests and agent self-reports never count. | Applied to CLAUDE.md in the reconciliation pass. |
| C39 Embeddings | **RESOLVED**: one embedding profile per install, chosen at setup, stored as `halfvec`. | Docs 04 and 08 drop the fixed 1024-dimension `vector`. |
| C38 Company knowledge | **FOLLOW-UP (owner asked a clarifying question):** "Want memory itself, even per agent, always a part of vault?" The register entry was only about company-wide and cross-project knowledge, not each agent's private memory; being re-asked with clearer options. | Held until answered. |

## Round 11 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C38 Where knowledge and memory live | **RESOLVED (owner statement; verified in the original export)**: almost anything saved or written goes in the Vault (the Obsidian / Constellation-style knowledge graph). This includes each agent's persistent memory. Evidence: the DeepSeek export's Soul table lists "Memory Vault: Per-agent persistent memory" and the feature list says "Memory Vault: Obsidian-like docs with [[wiki-links]]"; agents "can access the project's Obsidian vault". **Principle (Claude's reading, to confirm):** the Vault holds every durable written artifact (agent memories, decisions, plans, research, summaries, the Constitution, Digital Twin pages, the Archive); PostgreSQL holds the append-only GC log, structured operational state (tasks, usage, scores, presence) and the search/embedding indexes over Vault files. | **Doc 08 (memory) must be redrafted**: memory notes are Markdown files (per-agent private area plus shared areas) written through the VaultWriter, with pgvector only as an index; docs 04, 07, 18, 25, 33 follow. New consequences to design: per-agent privacy inside one git repo needs an access layer in the Vault service (git itself has no ACLs; the owner can read all); every memory write is a commit, so VaultWriter needs batching and a queue; provenance/trust tags go in front matter; erasure (C01) for personal data inside Markdown files and git history needs its own answer (encrypted fields or a history-rewrite policy). |
| C42 Sign-in page | **RESOLVED**: doc 32's three-route scope (sign-in, pairing approval, recovery), off by default, showing no content. | CLAUDE.md wording about the sign-in page is corrected in the reconciliation pass. |
| C43 Presence | **RESOLVED**: eight labels (working, reviewing, thinking, in meeting, sleeping, researching, on vacation, helping another project) plus overlays such as "on break" and "waiting for approval". | Docs 09 and 23 adopt it; Bazaar.md §4 records the list. |
| C44 Migrations | **RESOLVED**: an explicit `migrate` command; the server at startup only checks the schema version and refuses to run on a mismatch. | Docs 03 and 04. |

## Round 12 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| C45 Calendar | **RESOLVED**: doc 24 owns `calendar_event`; doc 09 consumes it. | Docs 09 and 24. |
| C40 Status endpoints | **RESOLVED**: doc 02 defines the wire/status format and protocol version, doc 03 the live/ready probes, doc 23 the contents of the status page. | Docs 02, 03, 23. |
| C10 follow-up: partition count | **RESOLVED**: the number of GC-log hash partitions is configurable in the setup wizard and in advanced settings. Doc 04 supplies the default. Changing it after data exists needs a planned data move (the setting is fully free only before the first data). | Doc 04 and the setup wizard (doc 27/32). |
| C25 follow-up: merge credential | **RESOLVED**: both supported: a dedicated owner GitHub App with merge rights, or the owner's linked GitHub credential. Chosen in the setup wizard and changeable in settings. | Docs 14, 21. |

## Round 13 (2026-10-25)

| Register | Decision | Effect on the docs |
|---|---|---|
| Configurability rule | **RESOLVED (owner)**: wherever the design leaves a detail open (a default, limit, cadence, window, threshold, list, or policy choice), make it configurable by the Bazaar.Server operator instead of asking the owner to pick one value. Ship a safe default, expose it in the setup wizard and/or advanced settings, and record changes in the audit log. **Claude's reading of the limits (to confirm):** (1) DECIDED items and security invariants are not settings: hard-taint rules, key custody in the Identity Service, deny-by-default model policy, no subscription credentials, the owner's reading of all DMs. Settings may tighten these, never loosen below the shipped floor. (2) Shape choices that change a schema, the wire protocol or file layout (for example the edit cursor in doc 02, `gc_event` structure) cannot be runtime settings: they get one answer, and are listed as questions only when no safe default exists. (3) Settings that change legal or privacy exposure (erasure in Vault history, backup retention vs the erasure window, public-posting tiers) are operator choices among documented options, with the shipped default the most protective one and a "needs counsel" note. (4) Settings that affect other people (Council electorate, "bigger change" classes, Hive grants) are per-install policy that the operator sets and the Council can propose to change. | Every doc: each remaining owner question that is a plain value or policy choice becomes a setting with a default. Doc 03 owns a settings registry [PROPOSED]: typed key, default, scope (install, project, agent), who may change it, whether a change needs approval, and an audit entry on change. Docs 27 and 32 surface it in the setup wizard and advanced settings. |

## Round 14 (2026-10-25)

| Item | Decision | Effect on the docs |
|---|---|---|
| Versions | **RESOLVED (owner)**: SemVer `vMAJOR.MINOR.PATCH`; pre-release builds are `v0.x` with the placeholder codename "Beta"; v1.0.0 is a deliberate jump. Inspired by RESIBO V3. | `docs/VERSIONING.md`; `VersionPrefix` in `Directory.Build.props`; `Bazaar.Contracts.ProductVersion`. |
| Codenames | **RESOLVED (owner)**: majors named Z to A, theme "words that belong to both alchemy and the stars". Owner rejected Claude's first pick "Zodiac" and chose **"Zuhal"** (Arabic name of Saturn; Saturn is lead in alchemy) for v1.0.0; owner accepted Yliaster (v2), Xerion (v3) and Venus (v5) and rejected "Wandering Star" (v4); the owner rejected "Wolf" and accepted Wormwood (v4). **Update (owner pick, 2026-11-08): v4 is now "Weltseele" (anima mundi, the world soul), replacing Wormwood.** Owner pick (2026-11-08): v5 is now "Valthyrzmthl", replacing Venus; its meaning note is pending. Owner pick (2026-11-08): v3 is now "Xylokrator" ("ruler of the wood"), replacing Xerion. | `docs/VERSIONING.md` section 2. |
| Channels | **RESOLVED (owner)**: LTSC, Stable, Beta, Alpha and an owner-only Latest-Commit channel; the operator picks per install. Stable, Beta and Alpha are immutable tags on `main`; LTSC is a real branch. | `docs/VERSIONING.md` section 4; doc 30. |
| Version display | **RESOLVED (owner, 2026-11-12)**: plain SemVer with the commit appended, for example `0.1.0+a1b2c3d`. No `x` or `v` prefix and no zero padding. Release tags are `vMAJOR.MINOR.PATCH` with no commit. Applies to every CDAX project. Supersedes the zero-padded `xAA.BB.CC` and `vAA.BB.CC` forms of 2026-10-29 and 2026-11-08. | `docs/VERSIONING.md` section 1; `docs/release.md`. |
| Merging | **RESOLVED (owner)**: during full development Claude may merge PRs that pass the requirements (green CI on the head, no conflict, no blocking review). DCO sign-off for these merges is OPEN until before the first public release. | CLAUDE.md repo rules; `docs/VERSIONING.md` section 3. |
| Roadmap | **RESOLVED (owner)**: stay in Beta (v0.x) for a long while, through the owner's first projects on Bazaar; v1.0.0 only when truly ready, with no date. **PROPOSED**: Beta stages 1 to 9, extendable (relabelled from v0.1 to v0.9 on 2026-10-29, because stage numbers are not release versions). | `docs/ROADMAP.md`. |
| Provenance placement | **RESOLVED by Claude (schema shape, within C09)**: `source_trust`, `tainted_at_write`, `taint_sources`, `derived_from` live on `gc_event`; an edit is a `message_edit` event, so each version carries its editor's provenance. | Docs 01, 04, 15 aligned. |

## Round 15 (2026-10-25)

| Item | Decision | Effect on the docs |
|---|---|---|
| Target runtime | **RESOLVED (owner)**: target .NET 11 (GA expected November 2026), superseding .NET 10 LTS. `global.json` pins the newest 11.0 SDK (`11.0.100-rc.2.26504.105` at adoption); `Microsoft.Extensions.Hosting*` and `Microsoft.AspNetCore.Mvc.Testing` move to the 11.0 line; Npgsql, Avalonia, Testcontainers, Microsoft.Extensions.AI and xunit.v3 3.2.2 build and pass unchanged (no 11.x releases yet). .NET 11 is STS, so expect a move to .NET 12 LTS soon after it ships. | CLAUDE.md, README, CONTRIBUTING, implementation plan, Bazaar.Server.md; older "net10" mentions in design docs are historical. |
| Forward-facing compatibility | **RESOLVED (owner)**: write for the newest supported .NET and what follows. Prefer current, supported APIs and patterns; no obsolete or deprecated APIs; no pinning to older runtimes or older-runtime code paths; adopt each new .NET release soon after it ships; move RC/preview pins to GA once released. | CLAUDE.md "Decisions in force"; CONTRIBUTING.md. |
| Wire format (S6, doc 02 question 2) | **RESOLVED (owner)**: JSON, `System.Text.Json` source generation, behind `IWireCodec`. A non-.NET client is a fallback only, used if .NET cannot do something needed, and then it would be Rust (serde reads the JSON; no schema tooling). No Protobuf tooling is added. `Bazaar.Contracts` stays plain records (camelCase, explicit nullables, no polymorphic or tuple payloads) so a binary or schema-first codec can be added later behind `IWireCodec` with a mapping layer. Evidence: `docs/spikes/S6.md` (part 1; Protobuf was 43% smaller and about 5x faster to decode but equal under gzip, and no JSON-specific failure was found). Android part 2 and the NUC are unmeasured; only a JSON-specific failure there reopens this. | Docs 02 and `Bazaar.Server.md` s3; CLAUDE.md; `docs/implementation-plan.md`. Unblocks W1 and W2. |

## Round 16: spike results (2026-10-25)

Entries come from the Consequence sections of the merged spike docs in `docs/spikes/`. S6 is already recorded in round 15. S25 comes from its result doc `docs/spikes/S25.md` (Linux and Windows halves), which lands with the Windows-half PR.

| Spike | Result | Decision / effect | Still open |
|---|---|---|---|
| S5 Orleans vs hosted service | **fail** (idle memory) | Orleans 10.4.0 with one grain per agent used 96.3 MB idle working set for 20 agents against 34.7 MB for a plain hosted service (Windows 11, three runs each, ranges do not overlap). Wake p95 is sub-millisecond for both. The plain hosted service behind `IAgentScheduler` stays the base (doc 06 "Base choice"). | Lease/recovery code and "no state outside Postgres" were not evaluated, and there was no Linux run. The hosted variant had no Postgres client, which would add memory. |
| S11 Local terminal (ConPTY and PTY) | **pass** for both mechanisms | ConPTY (Windows 10.0.26300, .NET 10.0.13) and Linux PTY (bash, dash, .NET 11) pass shell, resize, colour, Ctrl-C and shutdown in 3 of 3 runs, with own P/Invoke and no third-party library. The host must clear the inherited Ctrl-C ignore flag (`SetConsoleCtrlHandler(NULL, FALSE)`) before spawning a pseudo console (note for doc 28). Doc 30 section 2 can rely on libc P/Invoke for the PTY layer. | **OPEN:** the terminal-emulation/widget choice and its licence against the OSI-only build (C23). Not tested under a GUI host, on older Windows builds, or with zsh. |
| S14 Graph layout tick | **inconclusive** | Layout stays server-side (C17 unchanged). Cloud 4 vCPU on .NET 11: 10k-node steady tick about 9.7 ms single-threaded and 4.8 ms parallel, against the 8 ms NUC budget. | **OPEN:** the 8 ms gate on the NUC (Wave B runbook step in the doc), the render half (owner Windows), Android, and whether the server ships single-threaded or parallel layout. |
| S16 SOCKS5 via `SocketsHttpHandler` | **pass** | `socks5://` works on .NET 11 (Linux) and .NET 10 (Windows), including user/pass. The outbound proxy setting is usable and not schema-only. Keep to `socks5://`. | `socks5h://` is rejected on Windows .NET 10 but accepted on Linux .NET 11: re-run on Windows .NET 11. `https://` proxy URIs worked only with validation bypassed: test a trusted chain and credentials. dotnet/runtime#102441 not checked. |
| S17 FreeLLMAPI surface (read-only half) | **partial** | The source read shows fallback can reach any enabled chain member and there is no caller exclusion list, so the "unpolicied upstream" branch applies. Bazaar.Server's own gateway enforces per-agent model policy and checks the served model and `X-Fallback-Trail`/`X-Fallback-Attempts` after every call (doc 05; no design change). Do not rely on `sk-cp-` profile keys for per-agent scoping until the v0.16.6 conflict is settled. | **OPEN:** the live forced-fallback test with a pinned version and non-Claude free keys (owner-supplied), plus the prompt-logging, usage and health checks. |
| S25 Postgres base backup, WAL archive and restore drill | **pass** (Linux and Windows, PostgreSQL 18.6) | The C10 restore policy (PITR to a timestamp, sequence floor above the surviving head, a `system` recovery entry recording the lost range, no sequence reuse) works on both paths tested: 3 of 3 runs each, P1 to P4 pass, restore to promotion about 2 to 3 s on 400k rows. Doc 04 WP4 and doc 33 WP8/WP9 can rely on this shape. | **Service run done** on the owner's PC: a registered Windows service (`postgres-s25`, NetworkService), four counted runs, all P1 to P4 pass (`docs/spikes/S25.md`). **OPEN:** pgBackRest or WAL-G as the engine (neither tested), a real RTO at realistic volume, an offsite archive for the RPO, and a live-crash loss window (the kill came after the archive caught up). |
| S23 LibGit2Sharp vs git CLI | **pass** (Windows) | LibGit2Sharp stays the default `IGitProvider` (C12 stands). `IGitProvider` states: one writer per checkout (host lock per worktree and a single merge lane); a startup step aborts unfinished merges and prunes stale worktrees. Engines can be mixed per operation. | **OPEN (design call):** LibGit2Sharp has no sparse checkout, so the `paths` argument of doc 18 `AddWorktreeAsync` needs a decision: CLI for that call, materialise only allowed paths, or enforce privacy at the Vault read layer. Not run on Linux; 10k+ commit histories, SMB shares, submodules, LFS, hooks and push/fetch not covered. |
| S3 GC log at scale | **pass** (Linux baseline; owner-PC run owed) | On Postgres 18.6 with 1M events and 16 hash partitions, median append p95 is 7.1 ms at 500 appends/s (limit 50 ms); 12 forced listener kills lost 0 of 28,800 events; 200-message page p95 4.4 ms; 10k replay 122 ms and contiguous. **Changes (coordinator, per owner defaults):** (1) NOTIFY is sent after commit by a coalescing notifier (newest seq per GC, one transaction every few ms), not by `pg_notify` inside the append transaction, which gave unstable tails (p95 115 ms in one repeat of three). (2) Consumers treat NOTIFY as a hint and read from a per-GC cursor that advances only over contiguous seq; a periodic head-versus-cursor sweep backs up the reconnect catch-up. (3) Default partition count 16 (64 made page reads about 4x slower). (4) No `(gc_id, created_at)` index by default; time-range reads resolve to a seq. (5) One GC tops out near 400 to 700 appends/s (`head_seq` row lock); bulk writers batch. Thresholds proposed in the doc are accepted. | **OPEN:** the same run on the owner's PC (replaces the NUC); the periodic sweep and multi-server fan-out were not tested. See `docs/spikes/S3.md`. |

## Status after round 14

All 45 register entries (C01 to C45) are resolved. Still open as FOLLOW-UP: the definition of "bigger changes" that need the owner's vote (C32); confirmation of Claude's reading of C18 (reader/actor split as the autonomy mechanism); the C10 restore policy (sequence floor plus recovery entry, doc 33) is PROPOSED, not confirmed; erasure for personal data inside Markdown Vault files and git history (consequence of C38); Windows KEK custody vs recovery on new hardware (doc 33 C1). Reconciliation of the 36 docs, the deep-dive docs and CLAUDE.md with this log is the next step.

## GLUE: wire-to-log mapping (2026-10-26, implementation decision, owner may revisit)

- **`n` is the message's first event seq** (`gc_message.first_seq`), not every `gc_event` row. The wire streams messages only, so non-message events do not appear as `n` values and clients see gaps in `n`, which the protocol allows.
- **`ev` is the seq of the event that wrote the current message version.** This replaces the separate `ev` counter that doc 02 proposed as Q1. It stays gap-free and ordered per GC, because seq is. Edits take an `ev` and no `n`, as doc 02 requires. Owner may still prefer a separate counter; this is the simplest mapping that is consistent with the log.
- **Head values:** `LatestN` is the highest message `first_seq`; `LatestEv` is the highest message event seq (both from indexed lookups, no full scan).
- **Body codec seam:** `IGcBodyCodec`. `PlaintextGcBodyCodec` is an INTERIM codec that stores UTF-8 unencrypted under the all-zero key id. It must be replaced by the per-person key codec (doc 04 Q2, doc 14) before any real personal data is written.
- **Former members** lose the live stream entirely (only a full grant opens a stream). Replay to the leave seq is still available through the log reader. Stricter than doc 02's wording; owner to confirm.
- **Principal kind on the wire path:** `IGcAccessPolicy` receives only a principal id, so the owner shortcut does not apply to subscriptions. The owner must be a member or approved until doc 14 supplies kinds.
- **Open for owner:** does the owner read every GC by default on the wire (doc 01 says yes), and how is the owner identified in a session?

## Round 17 (2026-10-30): Constellation renderer backend

- **Conflict.** `Bazaar.Constellation.md` §1 and doc 19 mark native Skia through Avalonia as DECIDED and rule out other renderers. A later owner direction, relayed through the coordinator on 2026-10-30, asks for a Vulkan renderer (latest and future versions, forward-facing rule). Owner to confirm which one stands.
- **Owner decision (2026-10-30, relayed by the coordinator).** Vulkan with GPU instancing is the direction, not an experiment. Design for company-wide graphs of millions, possibly billions of nodes, very fast on phone (Android Vulkan) and PC. Skia stays only as a fallback behind the renderer interface. Billions cannot be drawn at once, so the design uses level of detail: Louvain aggregation at far zoom, chunks or tiles streamed by viewport, GPU culling and instanced draws, compute-shader layout, and a per-frame budget with separate phone and PC tiers. Budgets are PROPOSED until measured on the PC and phone.
- **Interim state (superseded in part by the owner decision above).** Doc 19 names no `IConstellationRenderer`. This change adds it as a renderer-agnostic contract in `Bazaar.Constellation.Rendering`, with frame ordering, interpolation, camera, LOD and hit-test logic that does not depend on the backend. The Vulkan backend (`Bazaar.Constellation.Vulkan`, Vortice.Vulkan 3.3.0) probes the loader and devices only. Its swapchain and drawing path waits for a GPU run on the owner's Windows PC.
- **Consequence.** The Skia path stays available behind the same interface until the owner decides. If Vulkan is confirmed, Bazaar.Constellation.md §1 and doc 19 are updated in the same change.
- **Bulk tile payloads (owner-approved, 2026-11-01).** Tile payloads may be binary over HTTP as a scoped exception to the JSON-only wire rule. Control messages stay JSON through `IWireCodec`. Format v1 is in `constellation-scale-and-lod.md` §3, with `tile_format_version = 1`. Default taken for the open items: the section 6 caps are starting values under the configurability rule, layout is hierarchical server-side with force layout only in focus neighbourhoods, and "billions" means one company graph per install.
- **Layout and clustering** come from the Constellation layout and Louvain work, which is not in the repo yet. The renderer consumes frames through fakes until those merge.

## Held packages: owner decisions (2026-10-30)

The owner confirmed these with full authority on decisions, and they are implemented in PR #112 and its follow-ups.

- **Org relation kinds:** `reports_to` and `lent_to` only (doc 24 default). Other kinds are a schema change.
- **Loan object:** loans carry a project scope, as ORG1 requires (doc 24 WP4 may refine the routing).
- **Sparse worktrees:** not built. VLT3 uses full worktrees until a libgit2 path exists, recorded in doc 18 (item 9).
- **TRUNCATE on `gc_event`:** already refused. `gc_event_no_truncate` (0001) is a BEFORE TRUNCATE trigger, and the foreign key from `wake_decisions` (0016) refuses first with 0A000. No new migration is needed. Keep the foreign key.
- **`calendar.*` settings:** registered in code as `CalendarSettings` and combined in `SettingRegistry.Known`. Rows added to the doc 03 table. The store still reads `SettingRegistry.Host` until it is wired to `Known`.

## Round 18 (2026-11-08)

| Item | Decision | Effect on the docs |
|---|---|---|
| RyuseiFuda | PROPOSED (planning, owner naming and direction, 2026-11-08): RyuseiFuda is the umbrella name for the macro board (doc 12), micro agent schedule and objective roadmap (doc 38); it is the answer to agent loop and scheduling. Inbox dedupe key is (agent_id, source_key, kind) where source_key is the GC seq or the fire_id (doc 06 conflict resolved as a safe default, owner may change). | docs 06, 12, 19, 23, 24, 26, 38; glossary in docs/deep-dives/Bazaar.md |

## Round 19 (2026-11-08): RyuseiFuda WP-R4 defaults

Defaults taken by WP-R4 (PR #339, squash-merged) for doc 38 open questions. Two were decided by the coordinator on 2026-11-08 and are marked as such (coordinator decision, needs owner confirmation). The rest are defaults the owner may change.

| Item | Default taken | Owner may change |
|---|---|---|
| Live cap | Counts active and paused triggers per target. Pausing does not free a cap slot, so resume can never push past the cap. | Decided by the coordinator, 2026-11-08. |
| Creation concurrency | `pg_advisory_xact_lock` keyed on the project, held for the cap check and insert. | No, unless the lock scope changes. |
| Refusals | Audited with no state change (`ryusei.trigger.refused`). | Yes, if refusals should stay unaudited. |
| Audit placement | Decided 2026-11-08 (coordinator): a create, pause, resume or cancel appends its audit row inside the same transaction as the state change (`ITransactionalAuditLog`), so a crash cannot leave an unaudited change. Refusals change no state and append on their own. Implemented in the follow-up to WP-R4. | Decided. |
| Coworker triggers | Per-call argument, default Allowed. `ask_first` and `off` refuse, since no approval flow exists yet. | Yes, once an approval flow exists. |
| Authority | Pause and resume: owner or a target agent. Cancel: creator or owner. Owner may target resting agents (the fire skips them). Agents may not target resting or retired agents. | Yes. |
| Idempotent create | Not implemented. Doc 38's per-(created_by, purpose, spec) minute window is deferred. | Yes. |
| Component dependency | `ryusei-schedule` depends on `kanban` only. It resolves `IAuditLog`, so audit must be enabled. | Owner may add `audit` to DependsOn. |
| Migration namespace | Closed 2026-11-16. The SQL folder `Data/Sql/ryusei` is the namespace `ryusei`. The folder is not renamed, because renaming it would change applied migration history (keyed by folder name). Doc 40 item 7 holds the component-id side. | None. |

**Open for owner:** none from WP-R4. The owner may still change any default above.

## Round 20 (2026-11-08): RyuseiFuda WP-R6 defaults

Defaults taken by WP-R6 (PR #344, squash-merged) for the event and watcher bridge in doc 38. The owner may change any of them.

| Item | Default taken | Owner may change |
|---|---|---|
| Watcher delivery | Event-driven, not polled. `pollSeconds` is stored but unused, because no Vault or PR event source exists to poll. | Yes, once a poll source exists. |
| Watcher debounce | A match on an idle watcher sets `next_fire_at = now + debounceSeconds`. A match on an armed watcher keeps the pending deadline, so a burst fires once. After a fire the watcher returns to idle. | Yes. |
| Refused fires | A refused fire consumes the pending match (WP-R5 behaviour). A match during a cooldown refusal is dropped. | Yes. |
| Event triggers | Fire once on first match, wake wakeable targets, then move to `fired`. No wakeable target gives `skipped_resting`. An expired `expiresAt` expires the trigger with no fire row. | Yes. |
| Outcome strings | Reused from WP-R5 (`woke`, `refused_cap`, `refused_cooldown`, `skipped_resting`, `error`). No new outcomes. | Yes. |
| GC scope | A GC event matches only predicates that name a GC id, since `gc` has no project column. Task events are scoped to their project. | Yes. |
| Watcher creation | A watcher is created with `next_fire_at` NULL, not `now`, so an idle watcher does not fire on creation. This changes the WP-R5 contract. | Yes. |
| Mapped events | Kanban: `task.transitioned`, `task.due_passed`, `task.blocked`, `task.unblocked`. GC: `gc.message` (author set for agent authors only) and `council.decision_recorded`. | Yes. |
| Vault and PR events | Not wired. No NOTIFY channel exists for Vault writes, and PR events are mapped in memory only. Triggers on these kinds can be created but will not fire. | Needs a source (follow-up). |
| Idle watcher expiry | Expires at the next match or tick, not at `expiresAt`. | Yes. |

**Known limits (follow-ups, not decisions):** a GC cursor starts at the first hinted head, so events committed before process start are not replayed; a kanban event lost while its LISTEN connection is down is not replayed; the candidate query has no partial index for active event and watcher rows (add with migration 0002 once volume is known); a second LISTEN connection for kanban runs beside the GC listener, which doc 04 does not describe.

**Coordinator decisions on the WP-R6 open questions (2026-11-08, owner delegated, safe defaults):**

| Item | Decision |
|---|---|
| Vault and PR event sources | Next source work after WP-R7: Vault NOTIFY and a persisted PR event table. Until then triggers on those kinds are inert. |
| `pollSeconds` | Kept reserved, unused. |
| Refused watcher | Re-armed, with a bounded retry count. |
| Idle watcher expiry | Accepted for v1 (expires at next match or tick). |
| GC and kanban catch-up | Accepted for v1. A catch-up read is added later. |
| Second LISTEN connection | Accepted. This deviates from doc 04, which is noted there. |

## Round 21 (2026-11-09): RyuseiFuda WP-R7 to WP-R11 defaults

Defaults taken by the RyuseiFuda merge train (PRs #349 to #353, squash-merged). The owner may change any of them.

| Item | Default taken | Owner may change |
|---|---|---|
| Per-agent wake cap (WP-R8, #349) | 30 wakes per agent per hour (`ryusei.max_agent_wakes_per_hour`, no floor). Counted from `inbox_item` rows of any kind, so digest-class rows overcount. | Yes. |
| Wake cap and pausing | The wake cap does not pause the trigger. Only the daily fire cap pauses at once. The refusal streak still auto-pauses. | Yes. |
| Refused one-shot timer (WP-R8) | Ends as `fired`, not retried. Same as cooldown refusals today. | Yes. |
| Fire audit (WP-R10, #350) | Every fire is audited in the fire transaction: `ryusei.trigger.fired` when woken, `ryusei.trigger.fire_refused` otherwise. Actor is `system`; the trigger creator goes in the payload. Payload carries ids, outcome and cause, never purpose text. | Yes. |
| Skipped and error outcomes (WP-R10) | Audited as `fire_refused`, since they wake nobody. | Yes. |
| Observatory events (WP-R10) | Not emitted. No publisher seam exists yet (doc 23). | Follow-up. |
| Micro pane view model (WP-R11, #351) | Ordering: active with next fire (soonest first), then paused (no fire last), then the rest. Client-side record only; not registered as a pane and has no Avalonia control. | Follow-up (WP-R4 supplies the wire shape). |
| Tool contract (WP-R9, #352) | `ryusei.schedule`, `ryusei.list`, `ryusei.pause`, `ryusei.cancel`. Parsing only. Authority, caps and target rules stay in the trigger rules and service. | Yes. |
| Tool caller context (WP-R9, #353) | Companion interface `IContextualTool : ITool` carries a `ToolCallContext` (agent, session, turn). The plain `ITool` path throws, so a bypass fails loudly. | Yes. |
| Agent directory (WP-R9, #353) | `IRyuseiAgentDirectory` resolves caller and targets. A retired caller counts as unknown. No project link exists in the schema yet, so the SQL directory takes a project id in its constructor. | Yes. |
| Tool registration | Not registered at startup. No `ToolRegistry` is built yet. | Follow-up. |
| Schedule tool chain depth | Passes depth 0. `ToolCallContext` does not carry chain depth, so a loop woken by a fire could reset depth. **Must be fixed before the schedule tool is registered for agents.** | Follow-up (blocking for registration). |
| New GC from a fire (WP-R7, #346) | Title is the purpose, trimmed to 120 characters. Member cap 9. The GC id is deterministic from the trigger and its scheduled instant, so a retry does not create a second GC. | Yes. |

**Open for owner:** none blocking. The chain-depth fix is a prerequisite for registering the schedule tool, not for the merged code.

## Round 22 (2026-11-09): turn-path stores

| Item | Default taken | Owner may change |
|---|---|---|
| Agent post API | `GcAgentPostSink` (`src/Bazaar.Server/Agents/Turns/Posting/`) calls the raw `IGcLogWriter.AppendAsync`. No higher-level GC post service exists, and the wire `gc.send` handler needs a session principal and client-parsed mentions, so it cannot serve an agent post. | Yes, when a post service exists. |
| Mention parsing | Not applied. The sink attaches no mentions. Mention parsing and loop guards from doc 06 step 5 are a follow-up that must land before turns post to live GCs. | Needs a follow-up. |
| Loop guards | Not applied on the post path. `ILoopGuard` is not wired to the GC append. | Needs a follow-up. |
| Author and trust | Author kind `agent`, author id = agent id, source trust `agent` (soft taint, round 2). No session id. | No. |
| Body | Sealed by `IGcBodyCodec` before the writer, as the judgment poster does. | No. |
| Client message id | `turn:{turnId}:{sha256(text) hex}`, 106 characters at most. A retry of the same turn and text returns the original event. A different text in the same turn is a new event, not a silent duplicate. | Yes. |
| Text limit | Same as the wire send: `GcSendHandler.MaxTextLength` (64 KiB). Empty or whitespace text is refused. | Follows the `gc.message_max_bytes` setting when it is wired. |
| Registration | `AddGcAgentPostSink()` uses `TryAddSingleton<IAgentPostSink>`. The host supplies `IGcLogWriter` and `IGcBodyCodec`. The dispatcher and turn runner are not wired here. | No. |

Defaults taken by WP-TAINT for the session taint store behind `ISessionTaintStore` (doc 15). The coordinator chose them under the safe-defaults rule; the owner may change any of them.

| Item | Decision | Owner may change |
|---|---|---|
| Storage | Taint is persisted in Postgres, table `session_taint` in namespace `agent_turns` (`agent_turns/0001`). Namespace folder follows the component id `agent-turns` with `-` replaced by `_`. | Yes. |
| Keying and append-only | Keyed by `session_id`. Each save appends a full snapshot (level and every source so far). Update, delete and truncate are refused by the `gc_append_only` triggers. | Yes. |
| Read rule | The session's taint is its latest row (highest `seq`). No rows gives `SessionTaint.Clean`. | Yes. |
| No decrease | A trigger refuses a level below the session's latest level, serialised per session with an advisory lock. Taint never decreases (doc 15). | No (security invariant). |
| Registration | `ISessionTaintStore` is registered with `TryAddSingleton` in `AgentTurnsComponent`, over `NpgsqlDataSource`. The tool dispatcher is not wired by this change. Policy is unchanged. | Yes. |

Defaults taken by the in-flight call store (agent/wp-inflight), safe defaults on the coordinator's call. The owner may change any of them.

| Item | Decision | Owner may change |
|---|---|---|
| Table | `in_flight_call` (migration `turns_inflight/0001`): `call_key` primary key (`{turnId:D}:{callId}`), `state` CHECK in (`begun`, `completed`), `begun_at`, `lease_expires_at`, `completed_at`. Own namespace `turns_inflight`, because `turns` belongs to the taint store and `common/` is frozen. | Yes, before first production write. |
| Lease constant | `InFlightCallRows.Lease` = 10 minutes. It reclaims a row only; it never lets a call run again. | Yes. |
| Unfinished rule | A call is unfinished when its row exists and `state = 'begun'`, whatever `lease_expires_at` says. A begun call may have run, so a lapsed lease does not make it safe to repeat. | No: this follows the Unknown rule in doc 06. |
| Begin | Upsert to `begun` with a fresh lease from the database clock. A repeated begin after completion reopens the row. | Yes. |
| Complete | Sets `completed`. A missing key is a no-op. | Yes. |
| Registration | `PostgresInFlightCallStore` is registered with `TryAddSingleton` in `AgentTurnsComponent`, the file that holds the turn seams. The dispatcher is not wired. | Yes. |

## Round 23 (2026-11-11): production turn runner and context sources

Coordinator choices under the safe-defaults rule (the owner may change any of them). Marked DECIDED for the build (coordinator decision, needs owner confirmation); the owner's review can reopen any row.

| Item | Decision | Owner may change |
|---|---|---|
| Context sources | Three, in order: the charter seam (System), the GC backread (GcBackread), and the trigger message verbatim (Inbox). Workday board items are not a context source: the board is owner-only for reads (doc 12). | Yes (order and bounds). |
| Charter text | `ISoulCharterSource`, default `NullSoulCharterSource` (no text). `soul_versions` holds only the charter's SHA-256 and the preferences JSON, and the charter is a Vault file with no reader yet, so the seam is documented and empty until a Vault reader and the agent-to-soul mapping land. | Yes, when the reader lands. |
| GC read principal | The agent's own principal (`PrincipalKind.Agent`, id = agent id). `IGcReadAccess` decides membership, so an agent reads only GCs it is a member of, up to its left seq. A GC it may not read gets a fixed notice item, so the trigger thread is still found. | No (membership rule). |
| GC backread bounds | Last 20 messages of the trigger GC, each cut to 1000 characters. The trigger message is always included. | Yes. |
| Inbox section | The trigger message, verbatim, read at its GC seq. Inbox items are GC-backed in this build. | Yes. |
| Route | `Bazaar:Turns:Route`, default `claude-haiku-5-5`. The operator's gateway must resolve it. | Yes. |
| Wake loop | ~~Off by default.~~ Superseded by round 32: on by default. The production `ITurnRunner` is registered but built only when something resolves it. | Yes, by operator setting. |
| Tool offers | None. The runner's tool catalogue is empty, so no tools are offered to a turn yet (doc 06 dispatch is not wired). | Yes, when dispatch lands. |

## Round 24 (2026-11-11): turn starter, post guards, mention handles and the wake loop

Defaults taken by PRs #436, #438, #442 and #443. This round replaces the "Mention parsing" and "Loop guards" rows of round 22. The owner may change any row marked "Yes".

| Item | Default taken | Owner may change |
|---|---|---|
| Turn starter (#436) | One turn per call from the agent's due pending inbox items, read without claiming (`InboxRepository.PeekDueAsync`); the runner claims them by id. The wake reason is the kind of the highest-priority item. The trigger GC line comes from the first GC-backed item. | Yes. |
| Chain depth of a woken turn (#436) | The largest depth any item reports. A `ryusei_*` item carries its fire id in `source_ref`, and the depth is read from that fire. | Yes. |
| Unreadable fire depth (#436) | Fails closed: counted as `TurnStarterOptions.UnknownRyuseiDepth` (3, the maximum), never as 0, so the turn cannot schedule deeper. | No (security floor; the value may only be tightened). |
| Loop guard on agent posts (#438) | `GcAgentPostSink` checks `ILoopGuard` before the append. A tripped post is refused (`AgentPostRefusedException`), the turn ends as `PostRefused`, and its items and lease are released. The mention depth passed to the guard is always 0, and a retry is counted again. | Yes. |
| Guard trip record (#438) | Logged only. The guard kind and reason are not stored, and there is no Psych Ward hand-off yet. | Follow-up. |
| Mentions in agent posts (#438) | Parsed from the text as `@handle`, validated against the GC roster, and written as mention inbox rows after the append. `@here` and `@all` are ignored. Without a mention directory the sink attaches no mentions. | Yes. |
| Principal handle (#443) | Optional, unique, lowercase, in `principal_handle` (migration namespace `mentions/`). Shape `^[a-z0-9][a-z0-9_-]{1,31}$`; `here` and `all` are reserved. No row means not mentionable. | Shape and length: yes. Table and namespace: no. |
| Agent default handle (#443) | A slug of the agent's name: ASCII lowercased, other characters collapsed to `-`, trimmed, cut to 32. A taken slug gets `-2`, `-3`, and so on. Existing agents are backfilled by the migration, oldest first, including retired ones. | Yes. |
| Handles for new agents (#443) | Assigned at creation: `AgentRepository.CreateAsync` calls `IAgentHandleAssigner` after the insert. The two writes are not one transaction; if the handle write fails, the agent exists without a handle and `EnsureAgentHandleAsync` repairs it. | Yes. |
| Removing a handle (#443) | Not possible: no method and no DELETE grant. A handle can be changed. | Yes. |
| Wake loop (#442) | Behind `IAgentScheduler`; the first implementation is `InboxAgentScheduler`, a plain pass over the Postgres inbox. ~~Off by default~~ (on by default since round 32) (`Bazaar:AgentTurns:Scheduler:Enabled`). Enabled explicitly without a loop guard, or without what the turn runner needs (a model gateway), stops the host at start. | Default off: yes. Fail at start: no. |
| Wake loop limits (#442) | Poll every 2 s (minimum 100 ms), 20 agents per pass, 4 turns at once, 10 items per turn. Only `active` agents wake. A pass waits for all its turns. | Yes. |
| Wake loop and the guard (#442) | The guard is asked before each wake. A tripped agent is skipped and held for 5 minutes (`GuardTripBackoff`, in memory) before the guard is asked again; its items stay pending. | Yes. |
| Session per turn (#442) | A wake that names a card runs in the card's session (agent and card id), so taint carries across that card's turns; any other woken turn gets a new session id. Built (doc 06, "Session key"). | Follow-up closed. |
| Route and tools of a woken turn (#442) | One gateway route and one tool allowlist for every woken turn, from the scheduler settings. The route is required when the loop is enabled and is separate from `Bazaar:Turns:Route` (round 23); the allowlist is empty by default. | Follow-up (per-agent policy). |

**Open for owner:** none blocking. The GC component calls `AddGcAgentPostSink()`, so mentions in agent posts are live once #443 merges. Before the wake loop is switched on, the host must supply a model gateway.

## Round 25 (2026-11-13): owner decisions of the 2026-11-13 docs set

Note: this round is numbered 23 as the owner asked. Rounds 23 (2026-11-11) and 24 (2026-11-11) already exist above, so the number repeats. The owner may renumber this round. Each row names the doc that carries the decision. Rows marked "Follow-up" list a repo file that still disagrees and needs its own small change.

| Item | Decision | Doc that carries it |
|---|---|---|
| Licence | AGPL-3.0 for every repo, including `Bazaar.Sdk` and `Bazaar.Contracts`. Apache-2.0 is retired for those two packages. Csproj licence fields are AGPL-3.0-only. Follow-up: `NOTICE`, `README.md` (licence section and lines 29 to 30), `CLAUDE.md` decisions line, the `LICENSE` files in `src/Bazaar.Sdk` and `src/Bazaar.Contracts`, and `CONTRIBUTING.md` still say Apache-2.0 or the directory split. | 47 (section 3 and status of M1) |
| Module exception | The AGPL core carries a written module exception. Modules that use only the public module API may be under any licence, including closed commercial. Wording is for counsel. | 47 (section 6) |
| Contributions | DCO sign-off for modules and small fixes. CLA for core code, which keeps the right to relicense and to offer commercial licences. The CLA also applies to extracted repos. Follow-up: `CONTRIBUTING.md` has DCO only. | 47 (section 7) |
| Commercial licence | Dual licence. Pricing is decided later. Until customers exist: AGPL plus "contact us". No prices in any doc. | 47 (section 1 and 3) |
| Trademarks | A published trademark policy. Core marks (Bazaar, CDAX, key module names) are registered after clearance. "Codex" and "RUBEDO" need clearance before use in public names. | 47 (section 9) |
| Dependencies | Must be AGPL-compatible. Bundled dependencies are modules, with no separate dependency manager. | 47 (section 8), 42 |
| Agent budgets | Token and quota budgets only. No money caps. Cost is shown for display and analysis only. Doc 48 says "token and cost budgets"; read that as the cost part being display only. | 48 (AI agent safety), 23 |
| Soul export | Keeps the exact scope of doc 33: no memory, no reputation, no Passport. | 33 (update note), 07 |
| Memory export | A separate export of agent memory and reputation. Permissioned, audited, private to the company and its owner. Encrypted per subject. | 44 (section 4.x), 33 (update note) |
| Memory never on the Soul Marketplace | Agent memory and reputation are never part of anything published to the Soul Marketplace. The marketplace export is memory-free by design and by enforcement, and tested. The memory export has no marketplace target. | 07 (memory exclusion section), 44 |
| Agent memory and GraphDRAG | Belong to Constellation's server side (Server.Constellation), not a separate module. Server-held, owner-visible, per-agent isolation with role scoping, retention and crypto-erase, provenance on every item, correction and rollback, portable between servers. | 19 and Bazaar.Constellation.md (governance section) |
| Release channels | Stable, beta, nightly and LTS releases. Staged rings (canary, early, broad) follow Kodo health signals. A bad release auto-halts. Update policies can follow any channel. | 49, 37 (build flow) |
| Governance | Owner-led, with a public roadmap and design RFCs. The owner keeps the final say. | 49 |
| Security programme | Security policy, private vulnerability reporting, advisories. Bug bounty later. | 49 |
| Client mnemonics | The whole client is navigable by mnemonics, not only Calcinato. A command palette lists every command, opened by a mnemonic with no Ctrl chords. Users remap; modules register and remap their own; conflicts are detected. Calcinato is Vim-style. Local NPU suggestions are off by default. | 41 (client-wide mnemonic navigation) |
| Kodo | The named Health API module, Bazaar.KODO (write as Bazaar.Kodo in code naming). Immutable runtime with A/B rollback, monitor pane in every client, health contract for every module, incident mode. A normal first-party module for now. | 46 |
| Data portability | Everything is exportable. Import any mass dump of docx, md and txt, plus Milanote, Miro, Trello, Obsidian and similar. Importers and exporters are modules. | 44 |
| Onboarding | Server setup is headless-first (wizard, declarative config, CLI, provisioning API, dry-run validation, Kodo verification), with one audit trail. Client first run is automatic pairing, an intro and a skippable keyboard-first tour. No sample-data sandbox. | 45 |
| Deps as modules | No separate dependency manager. PostgreSQL, pgvector and runtimes are modules tagged Deps. PG 18 and PG 19 are two versions of one module. Zero external installs for users. | 42 |
| Telemetry and crash reports | Per-company setting off, ask or auto, default ask. On-device redaction. Server files issues with fingerprint deduplication. Server-side diagnosis is labelled "unverified diagnosis". | 43 |
| Gap decisions | Module trust, roles, audit hash chain, disaster recovery, owner recovery, biometrics, retention, secrets, updates, AI agent safety, privacy law and the other gap cards. | 48 |
| Build flow | The server builds or regenerates `.msix`, `.apk` and `.exe`. Signing keys stay on the server. Clients update in place. No manual pairing. One company per install. Install and build-from-source are separate documents. | 37 (build flow), 41 |
| Onboarding and portability names | Pilot company is Bazaar.CDAX. Module names: Bazaar.GC, Bazaar.Constellation, Bazaar.RyuseiFuda, Bazaar.Conduit, Bazaar.KODO. CALCINATO is the terminal and ATHANOR is the IDE. | 41, 47 |
| Extraction | Kodo and Constellation.Renderer stay first-party modules until the owner asks for extraction. | 46, 19 |
| KEK custody default (doc 14, `identity.kek_provider`) | **DECIDED 2026-11-16 (owner card):** the KEK is protected by DPAPI on a Windows host, tied to the machine or service account. Other OSes use a protected key file (`file`). Supersedes the random key file default in code. | 14, 33 |
| Kanban fold into RyuseiFuda (owner, 2026-11-16) | Kanban is RyuseiFuda's macro board (layer 1, doc 38), folded under one name. Code moves into the RyuseiFuda module with forward migrations in the `ryusei` namespace. Stored `kanban.*` keys, the `kanban.transition` tool and the `kanban.deadline_scan` job kind are rewritten, and old names stay readable (`kanban.transition` is a read-only alias). The component ID `kanban` stays stable under the component-ID rule. Table names and board rules do not change. | 12, 38 (R4) |
| Principles | Open source, modern, novel, performant, forward-facing, modular first. Beta 0.x. | 42, 49, FORWARD-FACING.md |

**Open for owner:** the licence pricing (decided later); whether the module exception wording and the CLA mechanism (47, M4) are accepted by counsel; the number of this round.

## Round 26 (2026-11-17): "No web client" rule removed

| Decision | Owner ruling | Docs |
|---|---|---|
| "No web client" rule | Removed entirely (owner, decision card, 2026-11-17). The owner did not write it. It first appeared in CLAUDE.md in the foundation commit 71ee1047 (2026-10-25, PR #2) as an agent's paraphrase, under a "(owner's words ...)" label. The owner recognised it as not theirs. | CLAUDE.md; docs 02, 03, 20, 27, 29, 32, 35, 39, 46; CONFLICT-REGISTER; Bazaar.Server.md; Bazaar.Windows.md |
| Clients | Clients stay native, as already built. Native clients may embed web components such as Monaco (Bazaar.Server.md §1). | 27, 35 |
| Admin web panel | Needs no exception, because the rule it would have narrowed is gone. Its scope and sign-in are in doc 51 (on its own PR). | 51, 32 §4 |
| Read-only status page and narrow sign-in page | Unchanged. Their scope comes from docs 02, 03, 23, 32 §4 and 46 §15.5, not from the removed rule. | 02, 03, 32, 46 |

## Round 29 (2026-11-16): Kanban card revision and client move command

| Decision | Owner ruling | Docs |
|---|---|---|
| Kanban card revision and `board.move` | Decided by delegation: the owner's full-control instruction of 2026-11-16 (relayed by the coordinator) told the build to decide the wire shape without asking. Each `board.snapshot` card carries `revision` (the task version). `board.move` carries project id, card id, target state, expected revision and an optional reason. It runs `TransitionAsync` as the owner principal and answers `applied`, `conflict` (current revision), `refused` (blocker titles, reason; a PR-tied Review to Done is refused, C28) or `invalid`. Owner-only; others get `not_found`. | 12 (Card revision and client move command), 02, 29 (work package 9) |


## Round 27 (2026-11-18): Web admin panel mechanics

| Decision | Status | Docs |
|---|---|---|
| Names `Bazaar.Server.WebAdmin` and `Bazaar.Server.WebAdmin.Abstractions`, component id `web-admin` | PROPOSED (follows the module sides rule, 2026-11-17) | 51, 40 |
| Panel session: `/signin?audience=admin` hands off to `/admin/session/redeem`, which sets one HttpOnly, SameSite=Strict cookie; 15 min sliding, 8 h absolute; revocation ends it at once | PROPOSED | 51 section 5, 32 section 4 |
| Panel access = any `admin.*` capability or `kodo.view.status`; each section checks its own capability; no new role or capability names | PROPOSED | 51, 48 section 4 |
| Writes need `X-Bazaar-Admin: 1`, JSON and a matching `Origin`; a write is refused when its audit entry cannot be appended | PROPOSED | 51 |
| Selection commit and rebuild are separate audited actions; stale revision and concurrent rebuild are 409; rebuild takes an idempotency key | PROPOSED | 51, 37 section 4a |
| Providers are just modules on Core (owner, 2026-11-19). Core has no provider selector, no per-role one-or-many declaration and no `auto`/`none`/`all` strings. Any number of provider modules can be installed and all load; they are configured in the app; each consuming module decides how to use several. Supersedes the "one provider per role" text in doc 03 (#2, #16). | DECIDED | 03 |
| Actor attribution uses one `Principal` type (kind agent/user/service/system plus id) in Cdax.Core (no package references; `Scope` lives there too), text form `kind:id`, for audit, settings changes, module and install decisions, secret scopes and callers, approvals and telemetry consent; not AgentId-only (owner, 2026-11-19). Audit keeps its `actor` column and hash chain. | DECIDED | BAZAAR-COMPONENTS 4.2, 15, 14 |
| Resibo exchange (owner, 2026-11-19): incorporate every Resibo feature that benefits Bazaar as modules; conflicts become separate modules; docs 70 to 84 (ledger in 84) are PROPOSED designs. Resibo's repo is proprietary, so designs only, no code copied. Open owner questions are listed at the end of each doc and in 84 section 8 | PROPOSED | 70-84 |
| Wire transports and codecs (owner, 2026-11-19) | **DECIDED**: JSON over WebSocket stays as the default and the floor. Every other transport (HTTP/3 over QUIC, native QUIC, WebTransport, gRPC with gRPC-Web) and every other codec (MemoryPack, CBOR, MessagePack, Protobuf, others later) is its own optional module with `.Abstractions`, picked by the installer; transport and codec are negotiated per connection; the C# contract records are the single source, generated for every codec, with a published schema for outside clients. The Protobuf ban of round 15 is lifted for the gRPC and Protobuf codec modules only. Design details are PROPOSED. | `docs/design/90-wire-transports-and-codecs.md`; docs 02, 39; S6; CLAUDE.md |

## Round 30 (2026-11-19): Spike S2 result (Garnet on Windows)

| Decision | Status | Docs |
|---|---|---|
| Garnet on Windows is verified for the cache role. Spike S2 passed three of three runs on the owner's PC (record: `docs/spikes/S2.md`). Tested: Garnet 2.2.13 (official `win-x64-based-readytorun` release) with StackExchange.Redis 3.4.35. All five used checks passed before the kill and after restart (SET with expiry, GET, GET of a missing key, a 64 KiB snapshot, expiry). 1000 of 1000 keys survived `taskkill /F` and restart. Restart to first authenticated connection: median 1566 ms, range 1418 to 3932 ms. | MEASURED (spike result, not a design change) | 03, 11, 23, 35 |
| Windows persistence needs `--aof --aof-commit-wait`, restarted with `-r`. A control run without `--aof` kept 0 of 1000 keys, so persistence is required for data to survive a kill. Garnet binds loopback only with password authentication. | MEASURED | 03 |
| Presence over plain PUBLISH/SUBSCRIBE works through StackExchange.Redis, but handler order is not guaranteed (1 of 6 batteries out of order). Presence deltas must carry a sequence number or timestamp (doc 23 to specify). | MEASURED | 23 |
| Garnet stops being "only after S2" in doc 03 (cache provider module, work package 12): it is now a tested candidate at the versions above. The Windows Garnet provider reuses the Valkey module's StackExchange client, as both speak RESP. | follows from the measured result | 03, 40 |
| Not tested: power cut, concurrent clients, large data sets, checkpoint-only persistence, cluster mode. The latency figures are indicative only because the PC was shared with other agents. | NOTE | 35 |

## Round 30 (2026-11-19): Linux TPM-sealed KEK

| Decision | Status | Docs |
|---|---|---|
| `identity.kek_provider` gains an explicit `tpm` value (not folded into `file`); auditable, fails closed | **DECIDED 2026-11-19 (owner card)** | 14 |
| Shipped PCR policy: signed policy (PCR 7 plus a policy authorised by an offline-held signing key), key held in the owner's recovery bundle; fallback raw PCR-7-only policy if the owner declines to hold a key | **DECIDED 2026-11-19 (owner card)** | 14 |
| Sealing path: `systemd-creds` where systemd is present; direct tpm2-tools only on non-systemd hosts | **DECIDED 2026-11-19 (owner card)** | 14 |
| vTPM (swtpm, Hyper-V, QEMU) accepted as weaker custody: setup warning, custody class in the audit log, never counts as hardware custody for the doc 48 floors | **DECIDED 2026-11-19 (owner card)** | 14, 48 |
| Linux host that is itself a VM: default `file`, unless a vTPM is present and the operator opts in to `tpm` with the weaker-custody warning | **DECIDED 2026-11-19 (owner card)** | 14 |

## Round 30 (2026-11-19): Sealed storage for Soul data and other sensitive on-disk data

| Decision | Status | Docs |
|---|---|---|
| Soul data, agent memory working copies, cookie and Passport profiles and host bootstrap values are encrypted on disk with authenticated encryption under the KEK, and edits from outside Bazaar are detected on read and fail closed. Owner message `cmsg_01MC1BkUhiVHzqr38uyxWzeHKwHGpbCxbmcQVzZBXGVhhR` (2026-11-19): "soul data should be encrypted in their folders and shouldn't be able to be manually edited from the outside ... as well as any data that needs security like that." | DECIDED (owner); **not yet enforced for Soul data and agent memory as of 2026-11-30** (those modules still write plaintext; the sealed ports exist, wiring in progress) | 61, 07, 14 |
| Module `Bazaar.Server.SealedStorage` + `.Abstractions` (component id `sealed-storage`), reusing `IKekProvider`; not a new KEK, secret store or Vault. Security floor, not a setting. | DECIDED (follows the requirement) | 61, 40 |
| Format and manifest mechanics (AES-256-GCM, path and generation in the AAD, sealed manifest, anchor) | PROPOSED | 61 |
| Company Vault git history is sealed too; the KEK key file is sealed with an OS keyring where available (owner standing rules, relayed 2026-11-20) | DECIDED (mechanics PROPOSED) | 61 Q1, Q2 |
| The running Vault mount may hold plaintext only on the doc 63 encrypted volume or a tmpfs: a documented exception to the no-plaintext floor (doc 61 invariant 1), refused anywhere else. Owner ruling (card tap, 2026-11-20). | DECIDED (owner) | 61 invariant 1, "Vault adoption" |
| Vault adoption mechanics: the Vault repo is sealed at rest and mounted at the configured repo path under the operator mount root (verified tmpfs or attested encrypted volume); module `Bazaar.Server.SealedVault` + `.Abstractions` (component `sealed-vault`) decorates `IGitProvider` and reseals after every mutating call; a stale mount with unsealed refs is refused unless the operator adopts it; always on, with no switch | PROPOSED | 61 "Vault adoption", 40 |
| Passport adoption mechanics (WP4): browser profile metadata in scope `passport:<agent-id>`, cookie jars in `cookies:<profile-id>`, Chromium profile folders in `browserdir:<profile-id>`; module `Bazaar.Server.SealedPassport` + `.Abstractions` (component `sealed-passport`) implements the Browser module's profile and cookie ports; deleting a profile crypto-shreds its scopes; plaintext profile folders only under a verified mount root, wiped on close (see the next row) | PROPOSED | 61 "Passport adoption", 14 |
| Chromium profile folders may exist in plaintext only under the verified mount root (tmpfs or the doc 63 encrypted volume) while a browser runs, wiped on close: a documented exception to doc 61 invariant 1, refused anywhere else. Owner ruling (2026-11-22). Off unless the operator sets `Bazaar:SealedPassport:AllowPlaintextProfileFolders` (default false) and a verified `MountRoot`. | DECIDED (owner, 2026-11-22) | 61 invariant 1, Q3, "Passport adoption", 14 |
| Host bootstrap values (database credential, provider bootstrap values) live in sealed scope `host:bootstrap`, read through `sealed:<name>` references that fail closed, with a verify-then-wipe import of plaintext `file:` sources; module `Bazaar.Server.SealedBootstrap` + `.Abstractions` (component `sealed-bootstrap`). The KEK reference stays out of that scope (it is wrapped by the KEK). The `file` KEK key file is sealed by an OS keyring through `IKekKeyring` (libsecret on Linux, DPAPI on Windows), falling back to the protected plain file with an audited warning; `Bazaar:Identity:KekKeyring` = `auto` (default) or `required` | PROPOSED (mechanics of WP5 and Q2) | 61 "Host bootstrap" and "Trust chain", 03, 40 |

## Round 28 (2026-11-17): Soul binding and the agent post path (PR #605)

| Decision | Ruling | Docs |
|---|---|---|
| GC and Souls coupling | Interface only, no foreign key (owner, 2026-11-16). GC stamps events through `ISoulBindings`; the writer validates each stamp; a reconciliation reports dangling stamps to Kodo. | 01, 07, 40 |
| Agent-to-Soul mapping | Append-only `soul_agent_binding` (migration `souls/0002`) owned by `Bazaar.Server.Souls`. Supersedes the unused `agent.soul_version_id`. A retired agent resolves to no Soul; its history stays valid. | 06, 07 |
| Unbound agent posts | Refused by default. The operator may turn the requirement off while onboarding (`gc.require_soul_binding`, configuration `Bazaar:Gc:AgentPost:RequireSoulBinding`, shipped default on). | 07 |
| Loop-guard trip | Writes `guard_event`, one idempotent system notice and the Psych Ward hand-off (default no-op until doc 26 is built); the post is refused. | 06 |
| Binding writers | `ISoulBindingAdmin.BindAsync` is for the hire flow, which does not exist on the server yet; `RetirementCoordinator` ends the binding first. Until a hire flow exists, an unbound agent cannot post with the default setting. | 06, 07 |
| Not done in this change | Mention depth (needs the wake's depth on the inbox row, which doc 06 owns). @here/@all were left out here and are now handled, see Round 46. | 06, 01 |

## Round 29 (2026-11-19): Encrypted data folder

The round number is set at merge; other open PRs also add rounds.

| Decision | Status | Docs |
|---|---|---|
| The data folder (data root, including the PostgreSQL data directory) is encrypted at the folder level by Bazaar, as a hard install requirement. Owner, 2026-11-19 (message `cmsg_01MC1BkUhiVHzqr38uyxWzeHPuokZJa7aiq87n8BAaMdas`): "Encryption is on the disk data folder level." Operator whole-disk encryption does not satisfy it alone. | DECIDED | 63 |
| The host refuses to start on a missing, unmounted, unencrypted or foreign data folder, and never creates a key, volume or cluster at start (closes the chaos finding of PR #872, open item 1) | DECIDED as a requirement; mechanics PROPOSED | 63 section 5, 03, 14 |
| Mechanism: BitLocker-protected VHDX on Windows, LUKS2 container on Linux, volume key wrapped by the KEK provider, privileged volume unit plus unprivileged host guard, boot root beside the data root | PROPOSED (spike D1) | 63 sections 2 to 6 |
| More columns sealed by default (classes A, B, C) through one `IColumnSealer`; search copies stay plain inside the volume | PROPOSED | 63 section 9 |
| Modules `Bazaar.Server.DataVolume` (+ `.Abstractions`, `.Windows`, `.Linux`) and `Bazaar.Server.ColumnSeal` (+ `.Abstractions`) | PROPOSED | 63, 40 |
| Supersedes doc 61's inventory row "Postgres data directory: out of scope" | DECIDED (follows from the owner's message) | 61, 63 |

| The whole data root is inside the encrypted volume, not only the PostgreSQL folder | DECIDED (owner card, 2026-11-19) | 63 section 2 |
| Unlock after a restart is automatic now; owner unlock is built as the setting `storage.volume.unlock = owner` for later | DECIDED (owner card, 2026-11-19) | 63 section 6 |

**Open for owner:** external database mode (setting, default: refused unless attested); Windows Home hosts (default: not supported).

## Round 30 (2026-11-20): Claude Code CLI provider

| Decision | Status | Docs |
|---|---|---|
| A provider that drives the Claude Code CLI so agents can use the operator's own Claude plan instead of an API key | DECIDED (owner request, 2026-11-20) | 91, 05 |
| Terms finding: allowed is an end user signing in to the unmodified binary with their own plan; not allowed is Bazaar handling the login, using the Agent SDK with plan credentials, sharing a plan, or reselling. Round-the-clock fleet use is outside "ordinary, individual usage" and risks the account | RESEARCHED (primary pages read 2026-11-20) | 91 section 2 |
| Guard rails T1 to T9: unmodified binary only; Bazaar never touches the login; token env var refused; one login, one human; off by default with acknowledgement; conservative caps; stop on rate limit or account error; API key mode as the compliant fallback | PROPOSED | 91 section 2 |
| C14 sentence "no subscription login can be configured" narrowed: the gateway still never holds a subscription credential; the CLI provider is the one exception route (usage identity `subscription`) | PROPOSED | 05, 05b |
| One model step per CLI process, tools off in the CLI, tools offered as definitions only through a loopback MCP bridge, calls executed by `ToolDispatcher` | PROPOSED | 91 sections 5 and 7 |
| Modules: `Bazaar.Server.Gateway.Abstractions` (adapter seam extraction), `Bazaar.Server.Providers.ClaudeCode` and `.Abstractions` | PROPOSED | 91 section 4 |

## Round 31 (2026-11-19): browser placement

| Item | Decision | Effect |
|---|---|---|
| Anonymous browser placement (refines C22) | **DECIDED (owner card, 2026-11-19): shared browser VM.** Anonymous profiles (no credentials) of all agents run in one light shared browser VM, each in its own OS user, sandbox and profile directory, with egress through the per-agent proxy. Account profiles (Passport cookies) stay in each agent's own VM as C22 decided. Browsers do not run on the server host. | Doc 59 section 7. C22's "third VM only if needed" is used as one shared VM, not one per agent. Site discovery and triage happen in the shared VM; sign-up and logged-in use happen in the agent's own VM under the existing Tier 2 and whitelist rules (docs 14, 15, 36). |
| Peer vote on a new site | **DECIDED (owner card, 2026-11-19): a unanimous Council vote opens reading only.** Agents triage a site and vote (Council, doc 10). A unanimous vote allowlists it for login-free reading in anonymous profiles without the owner. A split or tied vote, and every new account or logged-in use, still needs the owner's Tier 2 approval, with the vote attached. Sites with unverified terms or terms that forbid automation stay Deny. | Doc 59 section 7. Narrows doc 15's "allowlist change is Tier 2" for the read-only anonymous case only; `vm.egress.allowlist_change_approval` keeps its floor for everything else. The `site_allowlist` motion mechanics are PROPOSED (docs 10, 15 to be updated with the code). |
| Peer approval of account creation | **DECIDED (owner, 2026-11-19, message cmsg_01MC1BkUhiVHzqr38uyxWzeHDe5fYjGqWyDEGiS58jGvgg):** "agents can get approval from their higher tier peers (claude, gemini, or anything in that frontier end) to approve making an account too. it doesnt always need me." Account creation stays Tier 2; senior peers may give the approval instead of the owner. | Doc 15 "Peer approval of account creation". Deny and Tier 3 limits are unchanged (terms that forbid automation, CAPTCHA, SMS, ID, legal terms). Every peer approval is audited and shown to the owner. Quorum: two senior peers (owner card, 2026-11-19). Legal terms (owner card, 2026-11-19): the agent may accept a site's terms itself as part of a sign-up that two senior peers approved; setting `security.account_approval.agent_accepts_terms`, shipped default false (protective, round 13), true on the owner's install; counsel review before the first public release. |

## Round 32 (2026-11-22): GC reactions and typing signal

| Item | Decision | Docs |
|---|---|---|
| Reactions are append-only `reaction` events in the GC log (add or remove one emoji on a message, per-GC seq, never purged); current state is a fold of the log; no-op changes write nothing | PROPOSED (owner direction, 2026-11-22: add to the wire and GC docs as PROPOSED, then build) | 01 "Reactions", 02 "Reactions on the wire" |
| Reactions never count as approval, vote, mention or wake; only members who may write can react | PROPOSED | 01 |
| Wire: `gc.react`, `gc.reactions`, `gc.reaction` (live-only push; state refilled by `gc.reactions`) | PROPOSED | 02 |
| Typing is ephemeral presence: `gc.typing` request and a `presence.update` typing delta to subscribers of that GC; not persisted, expires after `wire.typing_ttl_s` (5 s) without refresh, rate-limited | PROPOSED | 02 "Typing signal" |
| New settings: `gc.reactions_enabled`, `gc.reaction_emoji_max_bytes`, `gc.reaction_max_distinct_per_message`, `gc.reaction_max_per_person_per_message`, `gc.reaction_rate_per_minute`, `wire.typing_enabled`, `wire.typing_ttl_s`, `wire.typing_min_interval_s` (configurability rule, round 13) | PROPOSED | 01, 02 |
| Module `Bazaar.Server.GcReactions` (+ `.Abstractions`) carries the feature; nothing new lands in Bazaar.Server | PROPOSED | 01 WP15, 40 |

## Round 33 (2026-11-19): crash install binding

Owner decision card "Approve doc 32 crash install binding (PR 751, PROPOSED) so crash reports map to a person?", answered "Approve doc 32 change" by the owner in the project thread on 2026-11-19 at 03:20 UTC (card message id `cmsg_01MC1BkUhiVHzqr38uyxWzeHVPEQ17n7Dx43o6uWME2qzn`).

| Item | Decision | Docs |
|---|---|---|
| Crash install binding | DECIDED. A random `install_id` binds to the authenticated device on the first `crash.submit`; a different device presenting a bound id is refused. A person's installs are the installs of their devices, revoked ones included. `shared` installs have no owner and use the company key. The `crash_install` table is owned by the diagnostics module. | 32 "Crash install binding", 43 §12.1 |


## Round 34 (2026-11-22): Endpoint selection

| Decision | Status | Docs |
|---|---|---|
| Owner request: any agent may have several endpoints selected, and the choice is dynamic, performant and gives the best in general; borrow from open-source routers | DECIDED (owner request, 2026-11-22) | 92, 05 |
| A selector ranks the endpoints policy already allowed; the ranking is the fallback chain; filters, tiers, peak-EWMA latency, reliability, quota headroom, cost as a ranking signal only, affinity, strategies best, power_of_two, thompson, weighted_random | PROPOSED | 92 |
| Same-family fallback rule (doc 05) kept: the ranker only reorders or omits resolved candidates and never adds one | PROPOSED (no change to a DECIDED item) | 92, 05 |
| Modules: `Bazaar.Server.Gateway.Selection` and `.Abstractions`; no `gw_route.strategy` migration yet (routes are bound to profiles by settings) | PROPOSED | 92 |

## Round 35 (2026-11-19): server TUI

| Decision | Owner ruling | Docs |
|---|---|---|
| Server TUI | **DECIDED** (owner decision card, 2026-11-19 02:13 Manila, "Install wizard + live ops"): a full-screen terminal app, run over SSH or on the box, that runs the setup wizard headless and afterwards gives status, logs, Kodo health, modules, users and rebuilds. Supersedes the OPEN TUI status client in CLAUDE.md, doc 03 Q2, Bazaar.Server.md and the roadmaps. | 58, 03, 45, 40, CLAUDE.md, ROADMAP |
| Shape | A separate client module, never in the server process. One wizard engine, two prompters (plain `bazaar-admin` and the TUI). Terminal.Gui v2 proposed, pin checked in the spike. | 58 |
| Open | Ops-mode authentication for non-owner admins; remote use beyond SSH. | 58 |

## Round 36 (2026-11-22): wake loop on by default (overnight plan item 41)

| Item | Decision | Owner may change |
|---|---|---|
| Wake loop default | On by default (`Bazaar:AgentTurns:Scheduler:Enabled` = `true`), so a fresh company wakes agents on a card or a mention without a flag. Supersedes the "off by default" rows of rounds 23 and 24. Source: the owner's overnight plan item 41. | Yes, by operator setting (`false`). |
| Guards on the default-on path | Kill switch checked before every wake (`IAgentWakeGate`, answered by `Bazaar.Server.AgentSafety`; fail closed when none is composed). Loop guard asked before every wake, with no setting that disables it and limits validated at 1 or more. Gateway quotas and token budgets still apply to every turn. | No (security invariants). |
| Default-on with an unrunnable host | Idle with a logged reason; the host still starts. An explicit `Enabled=true` keeps the round 24 rule (the host stops at start). | Yes. |
| Setting audit | The host logs one line at start with the loop state and whether it came from the default or the operator. Changes go through host configuration, which follows the same change audit as other bootstrap options. | Yes. |

See doc 06 "Wake loop default" and doc 38.

## Round 37 (2026-11-22): shared cache-backed rate limiter

| Item | Decision | Docs |
|---|---|---|
| One host `IRateLimiter`, backed by the cache provider so counts are shared and survive a restart | PROPOSED | 15, 03 |
| `ICacheCounter` (atomic increment, TTL set on a new key) in `Bazaar.Server.Providers.Abstractions`; `ICacheProvider` unchanged; Garnet and Valkey implement it | PROPOSED | 03, 15 |
| Module `Bazaar.RateLimits.Cache`, component `rate-limits-cache`; sliding-window counter over two fixed buckets, TTL 2x window, window length in the key | PROPOSED | 15 |
| Increment first, undo on denial (never over-admits; a failed undo over-counts and fails closed) | PROPOSED | 15 |
| `Bazaar:RateLimits:CacheTimeout` default 150 ms; on timeout, error or no counter fall back to the in-process limiter, warn once per outage, recover automatically; never fail open, never throw | PROPOSED | 15 |
| The component replaces earlier `IRateLimiter` registrations, so it wins regardless of component order | PROPOSED | 15 |
| Open: whether a cache flush should fall back to the durable Postgres `rate_bucket`; whether the strictest limits (for example new repositories) should fail closed during an outage instead of using the in-process fallback | OPEN | 15 |

## Round 38 (2026-11-29): module repositories (owner)

| Item | Decision | Docs |
|---|---|---|
| Owner confirmed extraction of the decided shared libraries (Cdax.Core, Aludel, Kodo, Ouroboros, Tabula, Annales, testing kit, Rubedo, Constellation renderer) and the undecided candidates (telemetry, identity, settings, setup, Jobs, Backup, Blob, Notifications, Status, Portability, Screening, Conduit) as module repositories named `Module.<Name>` in `codex-alchemist-dev` | DECIDED | 85, convergence section 4 |
| Settings registry extracted to `codex-alchemist-dev/Module.Settings` (namespace `Cdax.Settings`, keys, registry, store and audit contracts, in-memory audit sink). Bazaar keeps the Postgres store, audit writer, security floors and built-in key sets, and consumes the module as the submodule `modules/Module.Settings` until a package feed exists (2026-11-29) | DECIDED | 85 section 5, 03 |
| Conduit repo `codex-alchemist-dev/Module.Conduit`: contracts and platform-neutral logic move; host adapter and providers stay in Bazaar; no `Bazaar.*` reference in the extracted repo | DECIDED | 39 (extraction section) |
| Extracted repos build and test alone (.NET 11, `dotnet format` clean) before Bazaar consumes them | DECIDED | 85 |
| Rubedo repo `codex-alchemist-dev/Module.Rubedo`, library namespace `Cdax.Rubedo`; the engine is out of Bazaar's `src/` | DECIDED | 41a, 85 (WP16) |
| Bazaar consumes extracted repos through a git submodule under `external/` and a project reference, because no package feed exists yet. Doc 46 item 13 names a package; that stays the target once a feed is decided. Interim choice made by Claude 2026-11-29 on the owner's instruction to decide routine calls. The owner may change it | INTERIM | 46 (item 13), 85 |

## Round 39 (2026-11-29): neutral module plus provider modules (owner)

| Item | Decision | Docs |
|---|---|---|
| Every feature with more than one possible back end is one provider-neutral module (contracts, pure logic, its own manifest) plus separate provider modules that implement it. The neutral module holds no third-party dependency and no OS-specific or vendor-specific code. A provider module references the neutral module's contracts only | DECIDED | 85, 02 |
| Provider repositories are named `<Neutral>.Module.<Provider>` (for example `Database.Module.Postgres` beside `Module.Database`; `Git.Module.LibGit2` beside `Module.Git`); the namespace is `Cdax.<Neutral>.<Provider>` | DECIDED | 85 |
| This supersedes every earlier line saying "providers stay in Bazaar" (doc 85 sections 2 and 5, doc 94 P-08, convergence section 4a). Until a provider's neutral module is extracted, the provider is split into its own module project inside Bazaar first, and moves to its own repository only after the neutral module has one | DECIDED | 85, 94 |
| No module references `Bazaar.Server`, and an `*.Abstractions` project references no implementation project and no third-party database or vendor type. Bazaar.Server (core) holds no feature or provider reference. `Bazaar.Architecture.Tests` enforces this, with a named allowlist that only shrinks | DECIDED | 85, CLAUDE.md |
| The module architecture audit (`plans/module-architecture-audit.md`, 2026-11-29) is the work list: 50 families, 12 OK, 27 partial, 11 broken. Database is handled by its own thread | DECIDED | 85 |


## Round 40 (2026-11-29): Embeddings and Blob provider split (applies round 39)

| Item | Decision | Docs |
|---|---|---|
| Embeddings: the neutral `Bazaar.Server.Embeddings` project holds no provider code. Its kinds are separate projects: `Bazaar.Server.Embeddings.Fake` (tests and development), `Bazaar.Server.Embeddings.Remote` (OpenAI-compatible HTTP) and `Bazaar.Server.Embeddings.Gateway` (waits for the gateway's embeddings call). Each has its own component manifest, creates its provider through `IEmbeddingProviderFactory` (in `Bazaar.Server.Embeddings.Abstractions`), and is composed by the host. The kind names and the `Bazaar:Embeddings` configuration keys do not change | DECIDED | 08 WP6, 40 |
| In-process ONNX embeddings stay OPEN (doc 08 WP6). No server ONNX provider is built. The client `Bazaar.Client.LocalInference` ONNX code is a separate client module and is not part of this split | DECIDED | 08 WP6 |
| Blobs: the neutral `Bazaar.Server.Blobs` keeps `BlobReadAccess`, `NoBlobGcLinks`, the read-access registration and the `Bazaar:Http` options. The filesystem store is `Bazaar.Server.Blobs.FileSystem` (`IBlobStore`, with its `BlobStoreOptions`). The Postgres GC links are `Bazaar.Server.Blobs.Postgres` (`IBlobGcLinks`), moved once the Database thread sets its contract. Names avoid a `File` namespace, which would shadow `System.IO.File` | DECIDED | 02, 85 |
| Blob provider registration is `Replace` or `TryAdd` from the provider projects, and the host composes them. Core (`Bazaar.Server`) keeps no provider reference after the code PR | DECIDED | 85, CLAUDE.md |
| `Module.Blob` (the extracted repo) still holds `FileBlobStore` and is left unchanged here. Moving it to a provider repository waits for the neutral module's extraction step | DECIDED | 85 |

## Round 41 (2026-11-29): one key-id-aware KEK contract

| Item | Decision | Docs |
|---|---|---|
| There is one KEK contract: `IKekProvider` in `Bazaar.Server.Identity.Kek.Abstractions`, key-id aware. `KekId` names the KEK new wraps use; `UnwrapAsync(keyId, wrapped, associatedData)` refuses a wrap made under a KEK id the provider does not hold. The duplicate `Bazaar.Secrets.Abstractions.IKekProvider` is removed, and `Bazaar.Secrets` uses the Identity contract directly | DECIDED (coordinator, 2026-11-29, per doc 40 canonical KEK) | 40, 14 |
| Every KEK provider module (file, DPAPI, TPM, OpenBao, Linux keyring, Windows secret store, software reference) implements this one contract. `SecretsKekAdapter` is removed; no bridge remains | DECIDED | 40, 14, 61 |
| Sealing and the secret store keep one custody path under the single host KEK, so a provider switch stays one re-wrap | DECIDED | 40, 61 |
| The start-screen "since last seen" dashboard is its own module: `Bazaar.Server.Dashboard` (assembler and `GET /dashboard/since-last-seen`), `Bazaar.Server.Dashboard.Abstractions` (`IDashboardSectionSource`) and `Bazaar.Server.Dashboard.Gc` (unread GCs, messages and mentions from the GC catch-up read). Sections are pluggable and ordered by `client.dashboard.order`; the doc 27 default order (awaiting you first) is used where doc 28 lists unread and mentions first | PROPOSED (agent, 2026-11-30; owner to confirm the order and the route) | 02, 27, 28 |

## Round 42 (2026-11-30): required data volume, owner approval verifier

| Item | Decision | Docs |
|---|---|---|
| The data volume guard is on for every host start. No boot root means refusal, exit 78. The only exception is the development opt-out (`DOTNET_ENVIRONMENT=Development` plus `Bazaar:Host:DataVolume:DevOptOut=true`), which is audited at every start | PROPOSED (owner approval pending). It applies the DECIDED owner requirement of 2026-11-19 (hard install requirement, refuse to start); the opt-out is new | 63 sections 5, 8, 10 |
| Stored module permission approvals are verified through `Bazaar.Install.OwnerApproval` over the owner device key registry; the publisher trust store is durable in `Bazaar.Install.Postgres` | PROPOSED (owner approval pending). It implements the DECIDED rule D9; the adapter and store layout are build detail | 42 D9, 48 section 1, 32 section 5a |

## Round 43 (2026-11-30): memory lives in Constellation

The round number is set at merge; other open PRs also add rounds. This entry applies DECIDED doc 19 "Agent memory governance" (owner, 2026-11-13) to the code layout. It adds no new owner ruling.

| Item | Decision | Docs |
|---|---|---|
| Agent memory and GraphDRAG belong to the Constellation family, not a separate module. `Bazaar.Server.Memory` and `Bazaar.Server.Memory.Abstractions` are removed. Contract types are in `Bazaar.Constellation.Abstractions` (namespaces `Bazaar.Server.Constellation.Memory.*`), logic is in `Bazaar.Server.Constellation` under `Memory/`, and `IVaultAccess` and `VaultPathAccess` are in `Bazaar.Vault.Abstractions` (namespace `Bazaar.Server.Vault.Access`) | DECIDED (follows doc 19) | 19, 08 section 11, 40 |
| There is no `memory` component id. `ConstellationComponent` (id `constellation`, also provides `feature:memory`) registers the memory vault; the `Memory:Vault:*` config keys are unchanged. Soft dependencies on `memory` become `constellation`, and `sealed-vault` depends on `constellation` | DECIDED (follows doc 19) | 08 section 11, 40 |
| A memory note is one Vault document node in the one graph. The revision and edge tables keep append-only history and attributes keyed by `doc_id` (doc 19 requires correction and rollback to keep earlier versions); they are not a second node set | DECIDED (follows doc 19, C38) | 19, constellation-memory-graph.md |

## Round 44 (2026-11-30): the secret store takes the host KEK, and old key tables fold into it

All entries are PROPOSED, owner pending. They apply the DECIDED round 41 (one custody path) and the DECIDED 2026-11-16 KEK custody default; they do not change either.

| Item | Proposal | Docs |
|---|---|---|
| The secret store has no custody setting of its own. `Bazaar:Secrets:Kek` and `Bazaar:Secrets:KekId` are removed (a stale value fails the start); the store wraps its scope keys under the one `IKekProvider` that `Bazaar:Identity:KekProvider` selects, so the Windows `dpapi` default reaches the store. `Bazaar:Secrets:Enabled` (default true) is the only switch | PROPOSED (owner pending) | 14, 40, 61 |
| Each OS provider registers its own `IKekProviderRegistration` behind its own platform guard; the secret store composition does no OS check and, with no provider registered, fails closed when the store is first resolved | PROPOSED (owner pending) | 14 |
| `ISecretStore` over `secret_scope_key` and `secret_record` is the one secret store. `soul_dek` is retired and `credential` loses its ciphertext columns (it stays as the registry), in three steps: copy (legacy rows untouched, marked `copied_at`), switch readers, drop in a later migration that refuses while a live row is uncopied. GitHub App keys and the signing key wraps move first | PROPOSED (owner pending) | 14 |
| The Windows CNG KEK (`Bazaar.Secrets.Windows`, TPM where present) is not selectable: `identity.kek_provider` is the DECIDED enum `dpapi`, `file`, `tpm`, `openbao`, and a fifth value is the owner's call | OPEN (owner) | 14 |

## Round 45 (2026-11-30): Identity gains an asymmetric signing key kind

| Decision | Status | Docs |
|---|---|---|
| Identity holds named signing keys (purposes `export`, `status`, `update`) with create, rotate, sign, verify and public-key export. No method returns a private key. Keys are sealed under the one KEK, and rotation needs approval (floor on). Algorithms: ECDSA P-256 built in; Ed25519 is a contract value that needs a supplied engine, because the .NET base library has none | PROPOSED (owner pending) | 14, 44, 76, 77 |
| Whether doc 77 `status.json.sig` may use ECDSA P-256 until an Ed25519 engine exists, and who holds the update signing key, are not decided here | OPEN (owner) | 46, 49, 77 |

## Round 46 (2026-11-30): broadcast mentions (@here, @all) [PROPOSED, owner pending]

| Decision | Detail | Docs |
|---|---|---|
| Broadcast mentions | Supersedes the "@here and @all are ignored" line of #438. The owner may always broadcast; a human co-member never; an agent only under `gc.broadcast_mentions = owner-and-agents-rate-limited` and within `gc.broadcast_mention_rate_per_hour` (default 2 [PROPOSED]) per GC and sender per hour. An allowed broadcast mentions every active member but the author (same `gc_mention` and inbox rows as individual mentions). A denied one is posted as plain text, not refused. | 01 |
| Rate counter | In-memory sliding one-hour window per (GC, sender) in `Bazaar.Server.Mentions`, behind `IBroadcastRateCounter`; a restart resets it. A Postgres-backed count can replace it. | 01 |
| Degradation | A missing or failing settings store, limit source or counter leaves owner-only in force. | 01 |
| Not done | `@owner` for a non-member owner (the writer validates targets against active members) and human mention spans (the wire carries ids, no spans). Both need the owner's call on the wire contract. | 01 |

## Round 47 (2026-12-06): the Constellation renderer is Vulkan only

| Decision | Detail | Docs |
|---|---|---|
| No Skia fallback | Owner, 2026-12-06, in words: "Delete skia entirely" from the Constellation renderer, and "don't break anything in the project just for constellation.renderer". Supersedes the 2026-11-01 Skia-fallback decision (round 3 consequence line, docs 19 and 36). The Constellation and the Git Solar System draw with Vulkan only; `BAZAAR_CONSTELLATION_SKIA` and `ConstellationBackend.Skia` go away. Where no device or window attaches, the pane shows a hard error with the reason; software Vulkan is for headless CI and pixel tests only (owner follow-up, 2026-12-06). The Git Solar System draws through the same Vulkan backend (its scene is already a ConstellationScene); its Avalonia canvas is now only the input layer and draws nothing. | 19, 36, 49, 74 |
| Avalonia.Skia stays | It is Avalonia's own renderer for chrome, Kanban, text panes, the Linux head and Avalonia.Headless. It is not part of this decision. | 27, 30, 36 |
| Order of work | Linux (X11) and Android native surface hosts first, so no head loses its graph; then the Skia canvas, the backend selection Skia state and the env variable are deleted. | 19 |

## Round 48 (2026-12-06): VM mount hard-link probes [PROPOSED, owner name pending]

| Decision | Detail | Docs |
|---|---|---|
| Real probes, then fail closed | Owner, on a decision card, 2026-12-06: "Build real probes first" for hard-link detection in `Bazaar.Server.VmMounts`, and then fail closed when no probe is composed. Per-OS provider modules (`Bazaar.Server.VmMounts.Linux`, `.Windows`) supply `IHardLinkProbe`; with none composed the mount scan refuses a tree that holds a regular file (new reason `HardLinkCheckUnavailable`) and health shows a degraded part. `NullHardLinkProbe` becomes a test fake. The design detail is PROPOSED until the owner confirms it. | 16 |

## Round 49 (2026-12-09): update signing key custody [owner's choice, card; build PROPOSED]

| Decision | Detail | Docs |
|---|---|---|
| Identity holds the update signing key | Owner, on a decision card, 2026-12-09: Identity holds the update signing key, sealed under the KEK, and every signing needs owner device approval. Recorded from the coordinator's relay of the card; the owner's own words are still to be added. | 49 (3.3), 37, 14 |
| The existing rebuild approval is the gate | The approval unit is one rebuild (`IRebuildSigningApproval`, already built), not one signature and not a new provider. PROPOSED, owner name pending. | 49 (3.3), 46 |
| Clients verify the signature and the SBOM against the pinned key | Linux updater, SPKI-pinned builds. PROPOSED, owner name pending. | 49 (3.3), 30, 37 |
| Rebuilt clients publish to the update feed | Owner, on a decision card in the project thread, 2026-12-09: doc 37 section 4e accepted as written (archives per OS, Identity-signed manifest, feed route, server swap then client build then publish). The PEM update-key form in the company identity stays PROPOSED. | 37 (4e), BAZAAR-COMPONENTS 3 |

## Round 50 (2026-12-14): owner decisions of 2026-12-06 to 2026-12-10 recorded

Rows added by the weekly-audit G1 brief. Each row gives the owner's words or card where the thread has them. Where it has only the PR body or the project memory record of the decision, the row says so, and no card reference is invented. A row marked "NO VERBATIM QUOTE, confirm by card" is for the coordinator to confirm with the owner.

| Decision | Detail | Docs |
|---|---|---|
| Start-up check: degrade, not refuse | Owner, 2026-12-06 (recorded in PR #2372; NO VERBATIM QUOTE, confirm by card): when the coding harness is enabled but a port is unbound, the host starts with the harness disabled and a health warning that says why. Host-composed harness ports follow the same rule. DECIDED. | 17 "Start-up check: degrade, not refuse"; BAZAAR-COMPONENTS 4.3 |
| Watchdog and hardware-probe on by default | Owner, 2026-12-06 (recorded in PR #2374; NO VERBATIM QUOTE, confirm by card): watchdog and hardware-probe on by default; export-framework, narrative and sleep-wake off until enabled. DECIDED. The `enabledByDefault` field that carries this is PROPOSED (see the next but one row). | 74 "Default enablement"; 75 "Default enablement"; BAZAAR-COMPONENTS section 3 |
| Traces without a database: refuse, not remember | Owner, 2026-12-06, decision card "Remove fallbacks" (recorded in PR #2377; the quoted words are from the PR body, NO VERBATIM OWNER QUOTE, confirm by card). With no database the host keeps no `tool_calls` or subagent trace in process memory; `IToolCallTrace` and `ISubagentTrace` resolve to unavailable stand-ins. DECIDED. | 17 "Traces without a database: refuse, not remember" |
| Safety stores fail closed with no database | Owner decision, 2026-12-06 (recorded in PR #2402; NO VERBATIM QUOTE, confirm by card): nonce, token budget, kill-switch and containment stores fail closed and never fall back to process memory. DECIDED. | 15 "Safety stores without a database: fail closed" |
| GitHub rate state refuses without a database | Owner decision, 2026-12-06 (recorded in PR #2402; NO VERBATIM QUOTE, confirm by card). With no database `IGitHubRateState` is unavailable, its reads throw, and `github:rate-state` reports degraded. DECIDED. | 21 "Rate state without a database: refuse" |
| Kanban cycle check bound | Owner decision, 2026-12-06 (recorded in PR #2400; NO VERBATIM QUOTE, confirm by card): `kanban.max_tasks_per_project` bounds the cycle check only, not task creation. Above the bound a new blocked-by edge is refused with `graph_too_large`. DECIDED. | 12 "Limits" and the bound paragraph |
| Constellation memory spool content is sealed | Owner decision, 2026-12-06, as recorded in the migration header of `0005_memory_spool_seal.sql` (NO VERBATIM QUOTE, confirm by card). `constellation_memory_spool.content` is class A: new rows hold `content_ct`, `content_nonce` and `content_key_id`, and the plain column is NULL. DECIDED. | 63 section 9 (class A list, now names it); 61 |
| Windows Sandbox dropped for agent VMs | Owner, 2026-12-10, as recorded in the project memory of the owner's instruction (NO VERBATIM QUOTE, no message id on file, confirm by card): one Windows Sandbox instance runs per host, so an agent pair (two VMs) cannot use it. Hyper-V is the first Windows VM backend. microVMs stay Linux-host only. The sandbox is not an agent VM provider. Code still lists it as a candidate in `WindowsProviders.cs`, and the pair consumer refuses it by its declared limit. DECIDED. | 16 (status and backend list); 50 (status); 62 (provider table, section 1 and the coexist line) |
| Token budget: per-agent quotas only; withdrawn tiers | Owner typed approval, 2026-12-10: "I approve withdrawal" (message `cmsg_01MC1BkUhiVHzqr38uyxWzeHMUEZ3yd2ecrRFCC2VGV7Y5`, cited in PR #2692). The former DECIDED 11.3 (arbitrary-size budget amounts) and 11.4 (large-amount tier) are withdrawn and were never built. Owner card answer, 2026-12-10: token quotas are per agent only; there is no company-wide quota. DECIDED. | 48 section 11 (11.3 and 11.4 withdrawn; 11.5 DECIDED); 06 section "Token quota" |
| .NET targets: 11 and 12; .NET 10 dropped | Owner, 2026-11-30, in words (quoted in CLAUDE.md): "It's dotnet 11 and dotnet 12 now that 11 is the stable". The targets are .NET 11 (current stable) and the .NET 12 preview. .NET 10 is no longer a target. This narrows the "Target runtime" row above, which named .NET 11 and superseded .NET 10 LTS. DECIDED. | CLAUDE.md (.NET everywhere and the day-zero rule); this log, "Target runtime" row |
| enabledByDefault field | PROPOSED (owner pending): the per-component manifest field `enabledByDefault` and the optional-component rule. The per-module defaults of the Round 50 watchdog row are DECIDED and rely on this field. The general rule is still an open owner question. | BAZAAR-COMPONENTS 3 (lines 31, 107 PROPOSED; 109 per-module defaults DECIDED; Open Questions, owner item) |

## Round 51 (2026-12-18): Freehand harness adoption, owner card answers

Source: the Freehand report (`docs/research/reports/freehand-adoption-2026-12-18.md`) and PR #2870. Each row is the owner's pick on a decision card on 2026-12-18; the quoted words are the card option the owner chose (messages `cmsg_01MC1BkUhiVHzqr38uyxWzeHFVfb3KjbQr7ksfUs1D8Y7h`, `cmsg_01MC1BkUhiVHzqr38uyxWzeHMeoNX3oJP3muaiRMrkQnoy`, `cmsg_01MC1BkUhiVHzqr38uyxWzeHDtoZyyrznVTPVtv4VRUEfo`, `cmsg_01MC1BkUhiVHzqr38uyxWzeH4JQDo4hNFnCxUuTj4mLyGU`, `cmsg_01MC1BkUhiVHzqr38uyxWzeHP56vsp5npVkjxsR5jjnk9D`). Build mechanics around them stay PROPOSED in docs 06 and 17.

| Item | Decision | Effect |
|---|---|---|
| How an agent gets the `freehand` harness profile | **DECIDED (owner card, 2026-12-18): "You set it, no test".** The owner sets each agent's profile; `guided` is the default; no bench or comparison is required first. | Doc 06 "Harness profiles" item 2. |
| `shell` in the Windows VM | **DECIDED (owner card, 2026-12-18): "Yes, same tool".** `shell` gains a `vm` argument (`linux` default, `windows`) with the same jail, limits, redactor and taint marking. | Doc 17 "Freehand profile and model-set timeouts" item 4. |
| Turn length per profile | **DECIDED (owner card, 2026-12-18): "2 hours, token cap".** `freehand` turns run up to 2 hours with a 200-step runaway floor and the token quota as the budget; `guided` keeps 10 minutes and 40 steps. | Doc 06 "Harness profiles" item 5. |
| Where the editable working context lives | **DECIDED (owner card, 2026-12-18): "Constellation memory".** One agent-private working-context entry per turn in Constellation, edited through tools (and the in-VM command), not a file. | Doc 06 "Harness profiles" item 4. |
| Coordination tools as a command inside the VM | **DECIDED (owner card, 2026-12-18): "Build it now".** A `bazaar` command in both VM images forwards calls through the guest agent and guest channel, with no secret in the VM; calls go through the same dispatcher and GC posts stay visible. | Doc 17 "Freehand profile and model-set timeouts" item 5. |

## Round 52 (2026-12-18): the shell tool takes a full command line

Source: the owner's typed words on 2026-12-18 (messages `cmsg_01MC1BkUhiVHzqr38uyxWzeHBCgvAifrujDgjdiC4AzQfB` and `cmsg_01MC1BkUhiVHzqr38uyxWzeHWszb94nnbo2ETvni22PE6t`).

| Item | Decision | Effect |
|---|---|---|
| How `shell` runs a command | **DECIDED (owner, typed, 2026-12-18): "agents ALWAYS directly use the terminal in ALL of their VMs".** `shell` takes a full command line and runs it in the VM's own terminal: bash on Linux, the Windows terminal on Windows. The same path jail, timeouts, empty environment and redactor apply. Supersedes the argv-only rule (doc 17 "Shell and run_checks handlers", PROPOSED). | Doc 17 "Shell and run_checks handlers" item 1. |
| VM display | **DECIDED (owner, typed, 2026-12-18): "the VMs (at least for now) are HEADLESS".** The terminal must not depend on a desktop session or console window. | Doc 17 item 1; doc 16 headless default stands. |

## Round 53 (2026-12-19): default shell in Windows VMs

Source: the owner's answer on the default-terminal decision card, relayed by the coordinator on 2026-12-19 (NO VERBATIM QUOTE on file; confirm by card if a quote is needed).

| Item | Decision | Effect |
|---|---|---|
| Default shell in Windows VMs | **DECIDED (owner card, 2026-12-19): PowerShell 7 is the default.** `shell` on a Windows VM runs `pwsh.exe`; `cmd.exe` stays as a fallback when pwsh is missing. The Windows golden image must carry PowerShell 7. Supersedes the `cmd.exe` choice of round 52. | Doc 17 "Shell and run_checks handlers" item 1; doc 16 "Tools in the image". |
