# Bazaar design set (docs 01 to 39)

Status: DRAFT for owner review (2026-10-25) · 36 design docs · 487 owner questions in total · cross-cutting issues are in [CONFLICT-REGISTER.md](CONFLICT-REGISTER.md)

These drafts turn the decisions in `CLAUDE.md` and `docs/deep-dives/` into buildable designs, one subsystem per file, before any code is written. They were written in parallel from the brief in [_BRIEF.md](_BRIEF.md), so they overlap and sometimes disagree. The register lists those disagreements (45 entries: 14 BLOCKER, 21 SHAPING, 10 MINOR). Read the register's blockers before judging any single doc.

## Index

"Qs" is the number of owner questions in the doc's own "Questions for the owner" section. "Key dependencies" lists the docs whose contracts this one relies on most; the "Depends on" headers inside some drafts use placeholder names, so these columns were taken from the content.

### Core record and protocol

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 01 | [01-gc-data-model.md](01-gc-data-model.md) | The group chat as the append-only record: entries, per-GC sequence numbers, edits, DMs, mentions, trust tags, catch-up | 14 | none (base); feeds 02, 04, 06, 10, 12, 15 |
| 02 | [02-wire-protocol-and-sync.md](02-wire-protocol-and-sync.md) | One WebSocket per device: envelope, replay, heartbeats, backpressure, versioning, server-driven layout, push wake hint | 14 | 01, 04; auth from 32; push from 29 |
| 03 | [03-server-host-and-providers.md](03-server-host-and-providers.md) | `Bazaar.Server.Host`, OS providers, config, startup, shutdown, health, unattended operation | 14 | 04, 14, 16; spikes S1 to S4 (35) |
| 04 | [04-postgres-schema-and-migrations.md](04-postgres-schema-and-migrations.md) | PostgreSQL conventions, migration runner, GC append transaction, hybrid search, backup basics | 12 | 01, 03; every area table (see register C16) |

### Agents and company systems

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 05 | [05-model-gateway.md](05-model-gateway.md) | Bazaar's own model gateway: providers, per-agent policy, quota states, FreeLLMAPI setup, catalogue | 16 | 14 (secrets), 09 (quota to vacation), 23 (usage) |
| 05b | [05b-freellmapi-first-class-provider.md](05b-freellmapi-first-class-provider.md) | FreeLLMAPI as the testing source and first-class provider: base URL, key reference, `agent-default` route, limits (PROPOSED) | 4 | 05, 14, 34 |
| 06 | [06-agent-runtime.md](06-agent-runtime.md) | Agent lifecycle, wake model, turn loop, context assembly, tool dispatch, loop guards, crash recovery | 14 | 01, 05, 08, 09, 15, 24 |
| 07 | [07-soul-system.md](07-soul-system.md) | Soul record and versions, auditable judgments, roster presets, retirement, export format | 14 | 06, 08, 11, 14, 15, 24 |
| 08 | [08-memory-system.md](08-memory-system.md) | Agent memory kinds and scopes, SoulGuard validation, consolidation, trust tiers, retrieval, Hive boundary | 14 | 05, 07, 15, 18 |
| 09 | [09-work-life-simulation.md](09-work-life-simulation.md) | Shifts, breaks, vacations, curfew, quota-to-rest mapping, cover, presence | 15 | 05, 06, 24 |
| 10 | [10-council-and-voting.md](10-council-and-voting.md) | Council votes: sealed first ballot, reveal, one follow-up, escalation to the owner | 17 | 01, 06, 09, 12, 18 |
| 11 | [11-reputation-and-peer-review.md](11-reputation-and-peer-review.md) | Per-skill reputation from outcomes and peer review, anti-gaming, promotion | 15 | 12, 21, 10; Valkey cache (see C07) |
| 12 | [12-kanban-and-dependencies.md](12-kanban-and-dependencies.md) | Dependency board: transitions, derived Blocked, task service, gates | 12 | 01, 10, 15, 17, 21 |
| 13 | [13-skimmer-bouncer.md](13-skimmer-bouncer.md) | Gatekeeper that decides wake-now vs digest; defer-only, measured before enforced | 9 | 01, 05, 06, 09 |
| 24 | [24-company-systems-core.md](24-company-systems-core.md) | Constitution, Org Chart, Interrupt System, Company Calendar | 14 | 06, 07, 09, 12, 18 |
| 26 | [26-fun-systems.md](26-fun-systems.md) | Psych Ward, vent post, What If, Time Machine, Mirror Agent, Lucky mode, Playtest, Sidewalk | 17 | 01, 06, 09, 11, 13, 15, 16, 17, 18, 20 |

### Security, identity and external

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 14 | [14-identity-service-and-passport.md](14-identity-service-and-passport.md) | Identity Service and Soul Passport: credential custody, leases, GitHub App tokens, kill switch | 12 | 07, 15, 03, 21, 33 |
| 15 | [15-security-taint-and-approvals.md](15-security-taint-and-approvals.md) | Trust tags, session taint, approval tiers and flow, egress, audit, quarantine, rate limits | 14 | 01, 06, 14, 16, 17 |
| 21 | [21-github-integration.md](21-github-integration.md) | One GitHub App per agent, webhooks, PR GCs, PR lifecycle, rate limits | 13 | 14, 15, 18, 12, 11, 17 |
| 22 | [22-email-subsystem.md](22-email-subsystem.md) | External-only mail: four back ends, inbound screening, quarantine, outbound tiers, optional bait protocol | 16 | 01, 14, 15, 05 |
| 32 | [32-remote-access-auth-and-privacy.md](32-remote-access-auth-and-privacy.md) | Remote access options, sign-in and device credentials (no device pairing), tokens, sign-in page, roles, privacy settings | 12 | 01, 02, 14, 15, 04 |
| 36 | [36-community-and-external-platforms.md](36-community-and-external-platforms.md) | Disclosed bot participation in outside communities: policy matrix, tiers, quotas, kill switch | 13 | 14, 15, 21, 22 |

### Environments and engines

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 16 | [16-agent-vms-and-environments.md](16-agent-vms-and-environments.md) | Two VMs per agent, golden image, guest protocol, mounts, egress, resources, licensing | 13 | 03, 07, 14, 15, 17 |
| 59 | [59-desktop-density-and-guest-display.md](59-desktop-density-and-guest-display.md) | Screenshots and input for VMs and browsers without a viewer, the light desktop profile, browser placement, and the density governor (PROPOSED) | 2 | 16, 50, 14, 15 |
| 17 | [17-coding-agent-harness.md](17-coding-agent-harness.md) | Coding tools, edit formats, server-side verification, git workflow, review flow | 12 | 16, 15, 12, 21, 18 |
| 20 | [20-engine-integration-api.md](20-engine-integration-api.md) | Godot and Roblox adapters, capabilities, pane streaming, Studio bridge | 13 | 15, 16, 27, 28 |

### Knowledge

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 18 | [18-vault.md](18-vault.md) | Markdown Vault in a private git repo: links, writer, indexer, search, decisions | 12 | 01, 04, 05, 21 |
| 19 | [19-constellation-and-git-solar-system.md](19-constellation-and-git-solar-system.md) | Graph view and git visualisation: server layout, client Vulkan renderer, budgets | 10 | 04, 12, 18, 21, 27 |
| 25 | [25-company-systems-knowledge.md](25-company-systems-knowledge.md) | Health and Analytics, Digital Twin, Archive, Company Memory, Hive Mind, Talent Pool, Genetic Memory Transfer | 15 | 07, 08, 11, 18, 21, 23 |

### Clients and packaging

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 27 | [27-client-architecture.md](27-client-architecture.md) | `Bazaar.Client.Core`: stores, theme, keyboard model, layout, GC message pipeline | 14 | 01, 02, 20, 31, 32 |
| 28 | [28-windows-client.md](28-windows-client.md) | Windows head: IDE, Monaco, terminal, PR UI, Studio bridge, default apps, installer | 14 | 27, 02, 15, 20, 21, 31 |
| 29 | [29-android-client.md](29-android-client.md) | Development Console: fold layouts, radial menu, dictation, approvals, push | 13 | 27, 02, 15, 31, 32 |
| 30 | [30-linux-client-and-packaging.md](30-linux-client-and-packaging.md) | Linux client, packaging, versioning, server upgrade and rollback, signing, release pipeline | 14 | 27, 28, 29, 02, 03, 04, 33 |
| 31 | [31-local-coworker-npu.md](31-local-coworker-npu.md) | On-device inference: Intel and Qualcomm NPU paths, chips, voice cleanup, guards | 13 | 02, 05, 15, 34 |
| 90 | [90-wire-transports-and-codecs.md](90-wire-transports-and-codecs.md) | Pluggable wire transports (ws, h3, QUIC, WebTransport, gRPC) and codecs (JSON, MemoryPack, CBOR, MessagePack, Protobuf) as optional modules; negotiation; published schema; benchmark spike | 4 | 02, 39, 40, 42, 15, 32, 03 |
| 41 | [41-client-gui-customization-and-dsl.md](41-client-gui-customization-and-dsl.md) | Client GUI customization: typed, versioned JSON documents (theme, layout, commands, start) with scopes and sync; DSL question (not warranted in v1); client modules and plugin-pane options | 8 | 27, 02, 03, 15, 20, 38, 19 |

### Operations and quality

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 23 | [23-observatory-and-usage.md](23-observatory-and-usage.md) | Live agent activity, presence, usage accounting, quota surfacing, telemetry | 14 | 05, 06, 09, 04, 02 |
| 33 | [33-backup-dr-and-export.md](33-backup-dr-and-export.md) | What is restored, recreated or escrowed; PITR; keys; rollback rule; instance migration | 14 | 01, 03, 04, 08, 14, 16, 18 |
| 38 | [38-ryusei-fuda.md](38-ryusei-fuda.md) | RyuseiFuda ("shooting star ticket"): macro board, micro agent schedule and re-invocation, objective roadmap; owns agent scheduling and loop limits for it | 5 | 06, 09, 12, 15, 18, 19 |
| 39 | [39-conduit-remote-connectivity.md](39-conduit-remote-connectivity.md) | Conduit: remote connectivity as modules (`Bazaar.Conduit`): LAN mDNS, port forward, UPnP, cloudflared, overlays, relay, P2P ICE, Tor, SSH, bootstrap; offer rules and pins | 4 | 02, 03, 14, 15, 32 |
| 34 | [34-testing-strategy.md](34-testing-strategy.md) | Test layers, real-Postgres fixtures, fake gateway and cassettes, verification gate, evals | 13 | 02, 04, 05, 06, 15, 17 |
| 35 | [35-spikes-plan.md](35-spikes-plan.md) | 25 time-boxed spikes (S1 to S25) with pass criteria, fallbacks and run locations | 12 | spans 02 to 33 |

### Rendering (prepared, not extracted)

Not part of the numbered set. Status PROPOSED.

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| - | [constellation-render-core.md](constellation-render-core.md) | Boundary of the generic bulk-node render core (`Bazaar.Constellation.Rendering.Core`) and its future extraction steps; enforced by the architecture test `ConstellationRenderCoreBoundaryTests` | - | 19, constellation-scale-and-lod |

## How to review these docs

1. **Start with the register.** [CONFLICT-REGISTER.md](CONFLICT-REGISTER.md) lists 45 cross-cutting issues, each with a multiple-choice question and a recommendation. Its 14 BLOCKER entries must be answered before the affected code is written; answering them settles many per-doc questions at once.
2. **Then read each doc's "Questions for the owner".** Every question has a recommended default and a reason. Answering "default" is a valid answer. Ask yourself only where you disagree.
3. **Check the tags.** Only DECIDED items are requirements. Anything tagged PROPOSED, OPEN or RESEARCHED is a proposal or a question. Where a draft contradicts a DECIDED item, it says so in its own "Conflicts" section; the register merges those.
4. **Look at "Decided inputs" if a design seems odd.** It lists the decisions the draft treated as fixed, with their source. If an input is wrong or stale (see the last section of the register), the draft built on it is affected.
5. **Evidence labels are kept as the research gave them.** verified means a primary source was read (often through a summary), secondary means a snippet or news report, unverified means not read. Legal, licence and privacy points are research, not advice; "needs counsel" marks the ones that must go to a lawyer before a public release.
6. **Do not code from a draft yet.** The drafts are for owner review. Per `CLAUDE.md`, do not build on PROPOSED or OPEN items without asking; after your answers, the docs and the deep-dives need the edits listed under "Stale lines" in the register.

## Status legend

| Tag | Meaning |
|---|---|
| DRAFT | This design doc is written for review and is not approved. Every doc here is DRAFT. |
| DECIDED | The owner decided it (see `docs/deep-dives/Bazaar.md` for definitions). A requirement. |
| PROPOSED | A recommendation not yet decided. Do not build on it without asking. |
| OPEN | A question the owner has not answered. |
| RESEARCHED | A finding from the research notes; informs but does not decide. |
| REJECTED / CHANGED | Superseded or turned down; kept for the reasoning. |
| verified / secondary / unverified | Evidence status of a factual claim, as labelled in the research notes. |
| BLOCKER / SHAPING / MINOR | Register severity: decide before code / changes a design materially / wording, defaults or naming. |

## Recommended review order

Each wave builds on the previous one. Within a wave, the order is the suggested reading order.

1. **Register blockers C01 to C14.** They cut across the waves below.
2. **Record, protocol and host:** 01, 02, 04, 03. These fix the log, the wire and the server shell everything else attaches to.
3. **Model access and the agent loop:** 05, 06, 09, 13, 08, 07. The gateway, the runtime, work-life, wake rules, memory and the Soul.
4. **Security and identity:** 15, 14, 16, 17, 21. Taint and approvals first, then credentials, the VMs and the coding harness that run under them.
5. **Company systems:** 10, 11, 12, 24. Council, reputation, Kanban, and the Constitution and calendar that unblock Soul onboarding (07 cannot activate a Soul without an approved Constitution).
6. **Knowledge:** 18, 19, 25. The Vault first, then its graph and the derived systems.
7. **External-facing:** 22, 36, 20, 32. Mail, community platforms, engines, remote access.
8. **Clients and packaging:** 27, 31, 28, 29, 30. Shared core, on-device inference, then the three heads.
9. **Operations and fun:** 23, 33, 34, 26.
10. **Spikes last, but plan them early:** 35. Several register blockers (C07, C12, C13) are settled by a spike (S2, S23, S22); the cloud spikes can start before the owner has answered everything.

### Added 2026-11-13 (owner decisions)

Rows for the docs added on 2026-11-13. Docs 42 to 48 are DRAFT or DECIDED as their own status lines say. Doc 49 is in the same PR, with the status shown in its own header.

| # | Doc | Purpose | Qs | Key dependencies |
|---|---|---|---|---|
| 42 | [42-deps-as-modules.md](42-deps-as-modules.md) | Dependencies as modules: PostgreSQL, pgvector and runtimes as Deps modules, dual-version PG 18 and 19, zero external installs, supervised child process | - | 03, 04, 37, 46, 47, 49 |
| 43 | [43-telemetry-and-crash-reporting.md](43-telemetry-and-crash-reporting.md) | Client telemetry and crash reporting: deterministic capture, on-device redaction, per-company off, ask or auto, server-side issue filing and labelled diagnosis | 4 | 15, 23, 37, 46, 48 |
| 44 | [44-data-portability.md](44-data-portability.md) | Data portability: export bundles by data class, the separate memory export (4.x), import pipeline, importer and exporter modules | 6 | 04, 07, 08, 11, 14, 15, 18, 33, 48 |
| 45 | [45-onboarding.md](45-onboarding.md) | Onboarding: headless-first server setup with one audit trail, client first run with automatic connection (no pairing) and a keyboard-first tour; section 1.16 designs the graphical installer beside the installer TUI (58) | 6 | 03, 32, 41, 44, 46 |
| 58 | [58-server-tui.md](58-server-tui.md) | Server TUI: full-screen install wizard and live ops over SSH or on the box, a separate client module | 1 | 03, 45, 46, 51 |
| 46 | [46-kodo-health-module.md](46-kodo-health-module.md) | Kodo (Bazaar.KODO), the health module: immutable runtime with A/B rollback, monitor pane, module health contract, incident mode | 6 | 03, 23, 33, 37, 42, 48, 49 |
| 47 | [47-licensing-and-trademarks.md](47-licensing-and-trademarks.md) | Licensing, contributions and trademarks: AGPL-3.0 everywhere, module exception, DCO and CLA, marks and marketplace licence rules | 13 (M1 to M13) | 37, 42, 48, 49 |
| 48 | [48-gap-decisions-security-identity.md](48-gap-decisions-security-identity.md) | Gap decisions for security, identity, recovery, privacy, retention, updates and AI agent safety | 6 | 14, 15, 33, 32, 37, 46 |
| 49 | Pending (not in this PR) | Release channels, update policies, community and security programme, module API stability, accessibility and SBOM | - | 37, 42, 46, 47 |
| 93 | [93-client-visual-system-and-motion.md](93-client-visual-system-and-motion.md) | Client visual system: three themes, vivid hue family, acrylic materials, Fluid motion, phone gestures, foldable unfold | 7 | 27, 29, 41 |
| 94 | [94-notifications-channel-registry.md](94-notifications-channel-registry.md) | Notifications channel registry: one contract for push wakes, email and approval cards; extraction to Module.Notifications (PROPOSED) | 1 | 22, 85 |
| 95 | [95-bazaar-sdk.md](95-bazaar-sdk.md) | Bazaar SDK: a thin typed .NET client over the wire contracts (PROPOSED) | 1 | 02, 90 |
| 96 | [96-alert-module.md](96-alert-module.md) | Alert module: named tiers (green, yellow, red), one alert life cycle, reminders in the right GCs (PROPOSED) | 1 | 46, 94, 24 |
| 97 | [97-workload-authorization-grant.md](97-workload-authorization-grant.md) | Workload Authorization Grant (IETF draft): optional broker module that mints per-agent JWT grants; comparison with the credential broker (PROPOSED) | 3 | 14, 48, 15, 32 |
| 98 | [98-a2a-bridge.md](98-a2a-bridge.md) | Optional A2A bridge: foreign agents enter as hard-tainted external members, JSON-RPC binding only (PROPOSED) | 3 | 14, 15, 36, 80, 90 |
| 99 | [99-skills-module.md](99-skills-module.md) | Skills: digest-bound Agent Skills folders in their own optional module `Bazaar.Skills`, quarantine and approval (PROPOSED) | 3 | 07, 15, 18, 54, 80 |
| 100 | [100-desktop-shell-navigation-and-design-language.md](100-desktop-shell-navigation-and-design-language.md) | Desktop shell: rail/chat/tabs structure, vim-style modes, leader, motions and focus regions, design language (PROPOSED) | 7 | 27, 28, 41, 93 |
| 101 | [101-ui-revamp-tokens-control-themes-icons.md](101-ui-revamp-tokens-control-themes-icons.md) | UI revamp: theme schema v3 semantic tokens, Fluent control themes and one theme applier, icon module, bundled fonts, literal-colour scan (PROPOSED) | 7 | 27, 41, 93, 100 |
| 91 | [91-claude-code-cli-provider.md](91-claude-code-cli-provider.md) | Claude Code CLI provider: runs the unmodified `claude` program per model step on the operator's own login or API key; terms finding, guard rails, process lifecycle, streaming, tool bridging, rate limits (PROPOSED) | 3 | 05, 06, 14, 15, 46 |
| 92 | [92-endpoint-selection.md](92-endpoint-selection.md) | Endpoint selection: ranks an agent's allowed endpoints per call (filters, tiers, latency, reliability, quota, cost, affinity) and walks the ranking as the fallback chain; pure library, same-family rule kept (PROPOSED) | 1 | 05, 06, 45, 91 |
| 50 | [50-windows-sandbox-provider.md](50-windows-sandbox-provider.md) | Windows Sandbox VM provider behind IVmBackend (capability report, single-instance limit, no save or checkpoint) and typed host-compatibility metadata for modules | 8 | 16, 03, 41, 42, 49 |
| 56 | [56-offline-sync-module.md](56-offline-sync-module.md) | Offline editing with merge as module set: HLC, idempotent write queue, per-class merge rules, encrypted client queue (implements 49 section 4) | 8 | 01, 02, 12, 18, 19, 27, 48, 49 |
| 61 | [61-sealed-storage.md](61-sealed-storage.md) | Authenticated encryption and fail-closed tamper detection for Soul data, agent memory working copies, cookie profiles and bootstrap values (owner requirement 2026-11-19) | 2 | 14, 48, 07, 08, 18 |
| 70 | [70-issue-filer.md](70-issue-filer.md) | Issue filer (Resibo Telemetrees diagnostics to GitHub issues) (PROPOSED, Resibo exchange) | 8 | 84 |
| 71 | [71-dependency-watcher-and-proving-grounds.md](71-dependency-watcher-and-proving-grounds.md) | Dependency watcher and Proving Grounds (PROPOSED, Resibo exchange) | 8 | 84 |
| 72 | [72-access-grants-and-groups.md](72-access-grants-and-groups.md) | Access grants and groups (PROPOSED, Resibo exchange) | 8 | 84 |
| 73 | [73-content-screening.md](73-content-screening.md) | Content screening (PROPOSED, Resibo exchange) | 8 | 84 |
| 74 | [74-hardware-probe-and-resource-ledger.md](74-hardware-probe-and-resource-ledger.md) | Hardware probe and resource ledger (PROPOSED, Resibo exchange) | 8 | 84 |
| 75 | [75-watchdog-and-sleep-wake.md](75-watchdog-and-sleep-wake.md) | Watchdog and sleep/wake (PROPOSED, Resibo exchange) | 8 | 84 |
| 76 | [76-reimport-and-export-framework.md](76-reimport-and-export-framework.md) | Reimport and export framework (PROPOSED, Resibo exchange) | 8 | 84 |
| 77 | [77-status-incidents-and-support.md](77-status-incidents-and-support.md) | Status, incidents and support (PROPOSED, Resibo exchange) | 8 | 84 |
| 78 | [78-testing-kit-and-repo-hygiene.md](78-testing-kit-and-repo-hygiene.md) | Testing kit and repo hygiene (PROPOSED, Resibo exchange) | 8 | 84 |
| 79 | [79-account-guardian.md](79-account-guardian.md) | Account guardian (PROPOSED, Resibo exchange) | 8 | 84 |
| 80 | [80-mcp-access-and-tool-registry.md](80-mcp-access-and-tool-registry.md) | MCP access and tool registry (PROPOSED, Resibo exchange) | 8 | 84 |
| 81 | [81-program-logs-audit-vocabulary-and-retention.md](81-program-logs-audit-vocabulary-and-retention.md) | Program logs, audit vocabulary and retention (PROPOSED, Resibo exchange) | 8 | 84 |
| 82 | [82-pipeline-runs-and-job-classes.md](82-pipeline-runs-and-job-classes.md) | Pipeline runs and job classes (PROPOSED, Resibo exchange) | 8 | 84 |
| 83 | [83-client-patterns-from-resibo.md](83-client-patterns-from-resibo.md) | Client patterns from Resibo (PROPOSED, Resibo exchange) | 8 | 84 |
| 84 | [84-resibo-exchange-ledger.md](84-resibo-exchange-ledger.md) | Resibo exchange ledger (274 rows, conventions, conflicts, build plan) (PROPOSED, Resibo exchange) | 8 | 84 |
| 85 | [85-extraction-portability.md](85-extraction-portability.md) | Extracted libraries must work in any .NET project: portability rules, readiness checklist, extension points and audit hook; 49 rows, 16 work packages (PROPOSED) | 8 | 84, 76, 49 |
| 54 | [54-soul-marketplace.md](54-soul-marketplace.md) | Soul Marketplace (PROPOSED): decided nature and exclusions, bundle and import, what is open (v1 scope OPEN) | 5 | 07, 33, 44, 47, 48 |
| 52 | [52-git-modules.md](52-git-modules.md) | Git modules (PROPOSED): Bazaar.Server.Git engine, forge contract, owner-signed merge gate, GitLab adapter, Bazaar.Client.GitGui panes and provider UI modules | - | 14, 15, 21, 32, 40, 41 |
| 57 | [57-athanor-ide.md](57-athanor-ide.md) | Athanor IDE and editor: module split, host contract, bridge protocol, saves and drafts (PROPOSED) | 6 | 27, 28, 40, 41, 41b, 49 |
| 55 | [55-calcinato-terminal-module.md](55-calcinato-terminal-module.md) | Calcinato terminal: server-streamed agent terminals, local PTY terminal, in-tree VT emulator, Vim-style modal engine, `pane` wire frames (PROPOSED) | 4 | 02, 16, 27, 28, 41, 43, 48 |
| 60 | [60-legal-team.md](60-legal-team.md) | Legal team (PROPOSED): terms review before site votes and sign-ups, accepted-terms ledger, legal Souls, limits | 07, 10, 14, 15, 36, 59 |
| 63 | [63-encrypted-data-folder.md](63-encrypted-data-folder.md) | Encrypted data folder: the data root and PostgreSQL live in a Bazaar-keyed encrypted volume (BitLocker VHDX, LUKS2), fail-closed start guard, default column sealing | 4 | 03, 04, 14, 33, 42, 45, 46, 48, 61 |
| 64 | [64-gpu-graph-retrieval.md](64-gpu-graph-retrieval.md) | GraphDRAG retrieval over Constellation nodes: RAG plus DAG graph reasoning, multi-core CPU engine, optional GPU provider (PROPOSED) | 08, 18, 19, constellation-memory-graph |
| -- | [code-project-graph.md](code-project-graph.md) | Whole-project file graph with reference edges and agent blast-radius query, its own scope and pane (PROPOSED) | 4 | 19, 64, graph-index |
