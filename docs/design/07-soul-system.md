# Soul System

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 7
Depends on: `06-agent-runtime.md` (agent row, lifecycle states, wake), `04-postgres-schema-and-migrations.md` (conventions, key table), `05-model-gateway.md` (whitelists, identity lanes), `08-memory-system.md` (per-agent Vault memory), `09-work-life-simulation.md` (schedule), `14-identity-service-and-passport.md` (Passport, secrets), `15-security-taint-and-approvals.md` (provenance enum, taint, approval tiers, mount detach), `16-agent-vms-and-environments.md` (VM pair), `18-vault.md` (VaultWriter, decision files), `10-council-and-voting.md` (promotion, hiring, retirement votes), `11-reputation-and-peer-review.md`, `01-gc-data-model.md` (judgment messages, history) · Used by: `06-agent-runtime.md`, `08-memory-system.md`, `10-council-and-voting.md`, `14-identity-service-and-passport.md`, `25-company-systems-knowledge.md`, `33-backup-dr-and-export.md`

## Purpose
The Soul is an agent's complete identity: what makes it itself and different from its peers. This doc defines the Soul's parts and versions, how personality-driven judgments are audited, how agents are onboarded, created, retired and exported as presets. The agent row and its lifecycle belong to `06-agent-runtime.md`; this doc owns Soul versions.

## Decided inputs
- Soul = VM, personality, memory, reputation, history, accounts, learning; it drives real behavioural differences (`Bazaar.Soul.md` §1).
- Passport is a separate credential registry, never part of a Soul export (`Bazaar.Soul.md` §1; `14`).
- **Mount (DECIDED, owner, DECISIONS-LOG round 2, C02):** the per-agent scoped folder holds metadata plus a session-cookie profile, and is detached automatically on hard taint (`15`). Memory and reputation go through server APIs and the Vault, never the mount. Canary credentials, a separate share and a separate OS account per agent are required (`15`). The second share in `16` Q2 is an explicit exception.
- Two VMs per agent, Windows and Linux (CLAUDE.md; DECISIONS-LOG C03). Benchmarks size the pair; they do not choose it.
- Agent row and lifecycle states: `06` (C04). Schedule and availability: `09` (C04).
- Memory is a per-agent Vault area; structured state stays in Postgres (C38, round 11).
- Provenance uses `15`'s enum on every input; memory promotion uses `08`'s T0 to T3 tiers (C20).
- Approval ladder: `15` (C21).
- Promotion, hiring and retirement are Council votes. A unanimous vote passes; split or tied bigger changes go to the owner (C32).
- Decision records are Vault files `decisions/NNNN-slug.md`, written only through `VaultWriter` (C24).
- Personal fields are per-person encrypted payloads from day 1; erasure destroys the key and appends a tombstone (C01). Legal sufficiency needs counsel.
- Every edit keeps its version with an "edited" marker (CLAUDE.md; C09).
- Claude lane: the Claude member uses both the owner's Anthropic API key and FreeLLMAPI free tokens, by availability; usage records carry `identity: native | pooled`. Subscription logins stay off every route (C14, `05`).
- Per-agent model whitelists; no global `auto/*`. Charles and juniors use `custom/*` over a cheap whitelist with FreeLLMAPI (CLAUDE.md; `Bazaar.md` §3).
- Marketplace: optional, user-generated, behavioural presets only. v1 scope OPEN. Mirror Agent profile and preferences are excluded from exports (`26`).

## Design
Everything below is [PROPOSED] unless tagged DECIDED.

**Soul record parts**

| Part | Holds | Storage (owner) | Exported |
|---|---|---|---|
| Identity | name, role, avatar, GitHub App id, email address | agent row (`06`) | role only |
| Timezone, schedule | work-life settings | `09` | no |
| Charter | personality doc and prompt layers (Constitution ref, role, personal) | version rows here; text as a Vault file (Q7) | yes |
| Skills | Agent Skills folders, specialty tags (the digest-bound skill model, quarantine and approval are in `99`, PROPOSED) | refs; reputation evidence (`11`) | skills yes; tags self-declared |
| Preferences | structured style and tool choices | versioned JSON in `soul_versions` | no |
| Lessons | append-only entries with source GC seq, provenance tag and `08` tier | per-agent Vault memory area (`08`) | no (private memory) |
| Memory | persistent notes | per-agent Vault area (`08`, C38) | no |
| History | pointers into the GC log, no copies | refs (`01`) | no |
| Model policy | ref to the gateway whitelist (`05`) | ref | suggested whitelist, never a grant |
| VM pair | Windows and Linux VM ids | refs (`16`) | no |
| Accounts | Passport entry ids and labels | refs (`14`) | no |
| Reputation | derived view from the server | refs (`11`) | no |

**Versioning.** Charter and preferences change only by appending a `soul_versions` row: number, parent, SHA-256 of the content, author, reason, decision ref. Nothing is overwritten. Every message and judgment records the `soulVersion` it was produced under. Writes carry an expected version; a stale edit is rejected.

**Agent binding (owner, 2026-11-16: GC and Souls are separate modules that meet through contracts).** Which Soul an agent runs under is the append-only table `soul_agent_binding` (migration `souls/0002`): a `bound` row names the agent and the Soul, a `retired` row ends it, and the current state is the agent's latest row. There is no foreign key to `agent` or `soul_versions`; `Bazaar.Server.Souls` validates (a Soul must have a version before an agent is bound to it; a retired agent cannot be bound). Other modules use only `ISoulBindings` in `Bazaar.Souls.Abstractions`: `ResolveAsync` returns the Soul at the head of its chain, or nothing for an unbound, empty or retired agent (doc 06 "Retired"); `IsValidStampAsync` says whether a stamp names a real version of a Soul the agent is or was bound to, so history stays valid after a rebind or a retirement. `agent.soul_version_id` (doc 06) names no table and is superseded by this binding. GC stamps events with the result (`01`, "Soul stamp"); an agent with nothing to resolve cannot post unless the operator turns `gc.require_soul_binding` off while onboarding (configuration `Bazaar:Gc:AgentPost:RequireSoulBinding`, default on). Binding is written by whoever hires the agent, through `ISoulBindingAdmin.BindAsync`, and ended by the retirement coordinator (`RetirementCoordinator` calls `RetireAsync` first). No production hire flow exists on the server yet, so until it lands an operator who creates agents by hand must bind them, or leave the requirement on and accept that those agents cannot post. A retired agent stops posting at its next wake, not mid-turn.

**Read-only profile route [PROPOSED, 2026-11-22].** `GET /agents/{agent_id}/profile` lets a client show an agent's profile card and version history (`Bazaar.Client.Souls`). It needs a signed-in person (401 otherwise) and answers 200 `{ "soul_id", "name", "role", "model_badge", "versions": [ { "version", "parent_version", "charter_sha256", "preferences_json", "content_sha256", "author", "reason", "decision_ref", "created_at" } ] }`, snake_case keys, `soul_id` and hashes as in `soul_versions`. It carries identity fields and version metadata only: no charter text, lessons, memory, accounts or history pointers (the table above marks those private). An agent that does not exist, is unbound, or that the caller may not read answers the same 404, so the route does not reveal which. Who may read is the server's rule behind `ISoulProfileSource` (the owner reads all, per the decided inputs); the route itself decides nothing. The rule shipped for it is the `read` capability across the company (doc 48 section 4), which the owner role holds. `role` is the agent row's free-text role (doc 24 Org directory; empty when unset). `model_badge` is the agent row's `model` label (doc 24 Org directory fields, PROPOSED: set when first-run setup seeds the agent; empty when unset). Used by the first-run walkthrough's "meet your first agent" step (doc 45 section 2.9). The Soul read path stays in `Bazaar.Server.Souls`; the route lives in its own module, `Bazaar.Server.SoulProfile`.

**Charter source [PROPOSED, 2026-11-30].** `ISoulCharterSource` (`Bazaar.Server.Souls.Abstractions`) gives the turn loop the charter of the Soul an agent runs under (doc 06 "Context assembly": the System section carries the Soul). `VaultSoulCharterSource` resolves agent to bound Soul to the head `soul_versions` row, reads `agents/<agent-id>/charter.md` through `IVaultPageReader` (doc 18) and checks its SHA-256 against the row. The hash is taken over the UTF-8 text with LF line endings and no trailing whitespace (`SoulCharterHash`). A missing binding, version or file gives no charter; a hash mismatch throws and the turn does not run with unverified text. `VaultSoulCharterWriter` writes the page and returns the hash for the version row; Talent Pool hiring uses it. There is no null default in production.

**Retirement wiring [PROPOSED, 2026-11-30].** `SoulRetirementObserver` runs `RetirementCoordinator` when an agent enters Retired. The Passport and token revokers are Identity's (`PassportRevoker` revokes credential leases; `TokenRevoker` runs the agent revocation, which covers App tokens), and `VmDiskRetirer` is Vms'. **VM disks [PROPOSED, 2026-11-30]:** the request now carries one child disk per VM (`ChildDisks`: the Windows and the Linux VM, from `IRetirementVmSource`, implemented by Vms) and the golden image parent of each (`ParentDisks`). Each VM step (stop, delete child, delete parent) runs over every disk and is recorded once per agent in the ledger: a failure on one disk fails the step and a re-run repeats the idempotent ports; a step counts as done only when every disk is done. Stop runs at once, because a stopped VM holds no session. Child disks are deleted only after the hold set by `soul.retirement.vm_retention`: `until-owner-confirms` (the default and most protective) keeps every disk until `SoulRetirementObserver.ConfirmVmDeletionAsync` runs for the agent (the owner's confirmation), and `days` keeps them for `soul.retirement.vm_retention_days` counted from the retirement, released by `ReleaseDueVmDisksAsync`. **Confirmation card and sweep [PROPOSED, 2026-11-30]:** when a retirement leaves disks held, the observer queues a `souls.vm-retention.sweep` job (Module.Jobs, hourly per agent, deduped per due time). Each run asks the owner for a Tier 2 approval (`IOwnerApprovalEnqueuer`, tool `soul.vm.retire`, one card per agent and round, so a repeat reuses it). An approved card runs `ConfirmVmDeletionAsync` and is then consumed; a denied card keeps the disks and ends the chain; an expired card starts the next round with a new card; otherwise the run calls `ReleaseDueVmDisksAsync` anchored to the retirement time, and queues the next sweep while anything is still held. Without Jobs nothing is queued; without the approval modules the sweep still releases day-window disks. The real Hyper-V and KVM deletes are on the owner PC test list. Parent disks wait until every child cut from the image is gone, and are then deleted only when the image is Retired and no VM that is not retired uses it. Vms checks the image state and the live children against its own store before it asks the backend to delete (`IVmBackend.DeleteParentImageAsync`; Hyper-V and KVM delete `<version id>.vhdx` or `.qcow2`, Windows Sandbox has no parent disks and refuses). Without the Vms module the request has no VM steps. The Soul's version chain is never touched.

**Bundles not exposed [2026-11-30].** `BundleExporter` and `BundleImporter` are not registered: Q6 (signing identity and tool) is unanswered, so there is no production signer or verifier, and `FakeBundleSigner` stays test-only.

**Auditable judgments.** A personality-driven judgment is a decision record. It is posted to the GC as an immutable message (`01`) and written as a Vault file `decisions/NNNN-slug.md` through `VaultWriter` (`18`). Reasoning is required, and the provenance of every input is logged:

```json
{"decisionId":"d_...","soulId":"s_...","soulVersion":7,"gc":"gc_...",
 "inputs":[{"seq":1042,"source_trust":"external"}],
 "options":["..."],"chosen":"...","reasoning":"...","confidence":"medium"}
```

The decision index is the set of `vault_docs` rows with `type=decision` (`18`). This doc adds no decision table.

**Mount composition [DECIDED content, C02].** The per-agent folder contains service metadata (names, handles, expiry) and the session-cookie profile for allowlisted sites. Nothing else. Hard taint detaches it (`15`); the agent then loses account access until a clean session.

**Onboarding.** A new Soul reads the Constitution (version hash recorded), then its role charter, then only lessons the owner has approved. It posts an acknowledgement in its GC. Blocked until the Constitution exists.

**Default roster (presets).** Presets are data files: a Soul template with placeholder identity. Shipped as examples; operators edit or replace them.

| Preset | Role | Model lane | Notes |
|---|---|---|---|
| Claude architect | architecture, review, hard reasoning | Anthropic API key and FreeLLMAPI, by availability (C14); Haiku and Sonnet whitelisted; Opus and Fable only if the live model list shows them | |
| Gemi research lead | research, docs, planning, PM | install's choice | |
| DeepSeek implementer | heavy implementation | V4 Flash, V4 Pro, 1M-context variants | free supply not guaranteed |
| Charles boilerplate | templates, scaffolding | `custom/*` over a cheap code-capable whitelist when FreeLLMAPI is installed; otherwise a pinned cheap whitelist | replaces `auto/cheap` |
| ChatGPT planning | planning, systems input | OPEN | role TBD (Q3) |
| Juniors | specialists | `custom/*` over a cheap whitelist | specialise from lessons and reputation |
| Legal team (Legal lead, Terms analyst, Adversarial reviewer, Terms clerk) | terms review, accepted-terms ledger; Legal lead is a frontier senior peer, no Council vote | frontier whitelist for judgment roles, cheap `custom/*` for the clerk | PROPOSED, doc 60; hired by Council vote inside a running Bazaar |

**Creation.** A Talent Pool template (`25`) is a preset without identity or lessons. Instantiating it creates an agent with a new GitHub App, an email address on an operator-configured domain, child Windows and Linux VM disks off their golden images (`16`), and empty memory. It runs as a Council hiring vote (C32).

Genetic Memory Transfer: a temporary subagent writes candidate lessons to a staging area tagged with its own provenance. Candidates enter a Soul only after review by the approver set in `soul.lesson_transfer_approver`. Nothing transfers automatically.

**Promotion.** Specialty tags and promotions are Council votes (`10`), fed by `11`'s evidence. A model whitelist change or a tool grant change is a Tier 2 approval under `15`'s ladder; whether a whitelist change is a "bigger change" under C32 is set by `soul.whitelist_change_bigger`. Promotion never changes a whitelist or grant as a side effect.

**Retirement.** Lifecycle states come from `06` (Created, Onboarding, Active, Resting, Retired). Retirement is a Council vote (C32). On retirement this doc's hooks revoke Passport entries and installation tokens (`14`), delete both child VM disks (durable data is host-side), and keep the Soul record and history read-only, as set by `soul.retired_history`. An open decision marks the Soul abandoned, never deletes it.

**Export (optional Soul Marketplace), format only.** A bundle is a behavioural preset.

```
manifest.json   schemaVersion, bundleVersion, creator, files{path: sha256},
                signature, license (from soul.export_licence), exclusions[], extensions{}
charter.md
skills/<name>/SKILL.md
```

Excluded: Passport, VM disks, GC messages, Vault content, Kanban, raw embeddings, memories, lessons, preferences, the Mirror Agent profile (`26`), reputation, and any text naming a person. Export runs a secret-pattern scan and human review.

**Import.** Quarantined. Verify digests and signature. Never execute `scripts/`. Drop imported grants, whitelists and reputation. Show the charter diff to the owner before activation. A valid signature proves origin and integrity, not safety.

### Settings

Settings registry rows (`03`, DECISIONS-LOG round 13). Shipped defaults are the most protective option where a row says so. Rows marked "needs counsel" touch legal exposure.

| Key | Type | Default | Scope (install/project/agent) | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `soul.promotion.peer_review_weight` | decimal 0 to 1 | 0 (peer reviews only suggest specialty tags) | install | operator | Council vote (C32) [PROPOSED] |
| `soul.lesson_transfer_approver` | enum: architect, owner, council | architect | install | operator | owner [PROPOSED] |
| `soul.charter_change_approver` | enum: owner, architect | owner | install | operator | owner [PROPOSED] |
| `soul.retired_history` | enum: readonly-until-erasure, readonly-indefinite | readonly-until-erasure | install | operator | owner [PROPOSED]; needs counsel |
| `soul.retirement.vm_retention` | enum: until-owner-confirms, days [PROPOSED] | until-owner-confirms | install | operator | owner [PROPOSED] |
| `soul.retirement.vm_retention_days` | int 1 to 3650 [PROPOSED] | 30 (used only when `soul.retirement.vm_retention` is days) | install | operator | owner [PROPOSED] |
| `soul.export_licence` | enum: none, or an SPDX id chosen by the author | none | install | operator | owner [PROPOSED]; needs counsel |
| `soul.whitelist_change_bigger` | boolean | true | install | operator; Council may propose a change | Council vote (C32) [PROPOSED] |

Numeric reputation starting weights stay in `11`'s PROPOSED table (Bazaar.md §5 still OPEN); this doc sets only how much peer review feeds promotion.

## Behaviour and edge cases
- Agents may propose charter changes; applying one follows `soul.charter_change_approver` [PROPOSED]. Memory, import or GC text never edits the charter directly (OWASP LLM01).
- Quarantined Souls keep visible, tagged messages; their lessons are not promoted.
- Reputation is a server-side derived view. Weights are OPEN; LLM peer reviews must not dominate promotion.

## Testing
- Real Postgres: `soul_versions` chain, expected-version rejection, retirement state from `06`.
- Vault fixtures: a judgment writes exactly one decision file through `VaultWriter`; direct writes are refused.
- Fake gateway: an out-of-whitelist model call is refused; a `custom/*` route resolves only to the cheap whitelist.
- Mount: a fixture folder holds only metadata and the cookie profile; a hard-taint signal detaches it; a canary credential planted outside the folder is never visible inside it.
- Export round-trip; secret scanner fails a planted key; planted preferences and Mirror Agent profile are excluded; imports keep grants empty; `scripts/` never runs.
- Retirement: Passport refs revoked, both VM disks deletion requested, history readable.
- Avalonia.Headless: profile card shows version and an "edited" marker.

## Work packages
1. Contracts: SoulVersion, DecisionRecord (judgment), Preset, Manifest types; provenance enum imported from `15`. Needs plan WP1.
2. Postgres: `soul_versions` migration only, per `04` conventions. No `souls`, `lessons` or `decision_records` tables. Needs 1 and plan WP2.
3. Versioning service with expected-version checks. Needs 2.
4. Judgment writer: posts the GC message (`01`) and asks `VaultWriter` (`18`) for the decision file. Needs 2 and `18`.
5. Preset loader and validator; default roster as data, including `custom/*` routes. Needs 1.
6. Retirement hooks (revoke Passport entries and tokens, delete VM disks), called from `06`'s lifecycle. Needs 3, `14`, `16`.
7. Talent Pool and Genetic Memory Transfer staging behind a Council vote gate (`10`). Needs 3, 6.
8. Bundle export: manifest, digests, secret scan, exclusion list. Needs 1, 3.
9. Import quarantine and verifier, with a fake signer. Needs 8.
10. Profile card and version history in `Bazaar.Client.Core`. Needs 3.
11. Mount composition: build the per-agent folder (metadata and cookie profile only) and detach on the `15` taint signal. Needs `14`, `15`.

## Conflicts
Remaining after reconciliation:
1. **Deep-dive text (fix in the same change):** `Bazaar.Soul.md` lines 12, 26, 28 and 54 and `Bazaar.md` lines 55, 58, 60 and 63 still carry the superseded mount, golden-image, topology and routing wording; CLAUDE.md's Claude-lane line still says "API keys only" (stale-lines table, C03, C14).
2. **Marketplace status:** `Bazaar.md` calls it DECIDED in nature; this doc says PROPOSED with v1 scope OPEN (Q1). Align after Q1.
3. **Bigger-changes definition (C32 FOLLOW-UP):** `soul.whitelist_change_bigger` sets the whitelist case; the full class list belongs to `10`, and until the owner defines it the rest is provisional.
4. **For `06`:** its `agent` row carries `schedule jsonb`, but C04 gives schedule to `09`.
5. **For `08`:** this doc no longer owns a `lessons` table; lessons are Vault memory entries (C38). `08` must confirm.
6. **For `11`:** its automatic promotion at LCB ≥ 0.6 conflicts with C32 (Council vote). It must say so.
7. **FOLLOW-UP (C38):** erasure inside Vault Markdown and git history is unanswered (Q5).

## Questions for the owner
1. Marketplace in v1? Default: no. The format is designed, not built; any bundle is optional, user-generated and behavioural only.
2. Constitution v1 seed: who writes it? Default: you write a one-page seed; Claude drafts the structure.
3. ChatGPT's role? Default: read-only planning reviewer, no write tools, until you decide.
4. Do judgments pin the exact charter version? Default: yes.
5. Erasure inside Vault Markdown and git history: encrypted payloads with key destruction, or a history rewrite? Default [PROPOSED]: encrypted payloads where the Vault layout allows, no history rewrite; needs counsel.
6. Export signing: which identity and tool? Default: the exporting agent's GitHub App identity plus an operator key; the signing tool is unverified.
7. Charter text: Vault file or Postgres row? Default: Vault file, with its SHA-256 in `soul_versions`; `18` to confirm.

MOVED TO SETTINGS: soul.promotion.peer_review_weight, soul.lesson_transfer_approver, soul.charter_change_approver, soul.retired_history, soul.retirement.vm_retention, soul.retirement.vm_retention_days, soul.export_licence, soul.whitelist_change_bigger (DECISIONS-LOG round 13)

ANSWERED: Passport mount is metadata plus a session-cookie profile, detached on hard taint; memory and reputation go through APIs and the Vault (DECISIONS-LOG round 2, C02).
ANSWERED: Charles and juniors use `custom/*` over a cheap whitelist with FreeLLMAPI; no global `auto/*` (reconciliation brief, 2026-10-25; CLAUDE.md).
ANSWERED: Promotion, hiring and retirement are Council votes; the owner decides only split or tied bigger changes; there is no owner approval step for promotion (DECISIONS-LOG round 9, C32).
ANSWERED: Decision records are Vault files `decisions/NNNN-slug.md` written through `VaultWriter` (DECISIONS-LOG round 7, C24).
ANSWERED: Edited messages keep every version with an "edited" marker (CLAUDE.md; DECISIONS-LOG round 1, C09).

## Soul Marketplace: memory exclusion (2026-11-13)

> Framing (owner, 2026-11-13): agent memory is not a separate store. Memory items are artefacts held in Constellation and in the contents of a Soul. The memory export below selects those artefacts; it does not add a new store.

Status: DECIDED (owner, 2026-11-13). PLANNED to build. The marketplace itself is OPEN for v1 scope (see Questions for the owner).

1. **Rule.** Agent memory and agent reputation must never be part of anything published to the Soul Marketplace. This covers Vault memory files, the memory index, memory kinds from doc 08, reputation history from doc 11, and any excerpt, summary or embedding of them.
2. **The marketplace export is memory-free by design.** The Soul marketplace bundle is the Soul export of doc 33, which has no memory, no reputation and no Passport. Its schema has no field for memory or reputation, so the bundle cannot carry them.
3. **Memory-free by enforcement, and tested.** The publish path refuses any bundle that contains a memory file, a memory index row, a reputation row or a Passport reference, even if the schema allowed it. The check runs on the bundle contents, not on the caller's intent. A test publishes a Soul that has memory and reputation and asserts that the bundle contains neither.
   **Built (2026-11-30):** `BundleExporter` classifies every extra file by path and content (`BundleMaterialClassifier`: memory and reputation path segments, front-matter and JSON keys, VM disk and embedding extensions) and refuses the whole export with `BundleExcludedMaterialException` when any file is excluded material, has a non-exportable declared category, or is a skill outside `skills/`. It never drops a file silently. Embeddings or summaries of memory inside prose cannot be detected by content; the caller must not pass them.
4. **Separate memory export has no marketplace target.** The memory export (doc 44, section 4.x) is private to the company and its owner. It is permissioned and audited (doc 48). It has no upload target and no marketplace destination, and the publish path refuses it as a source.
5. **Preset and profile content only.** A marketplace listing carries behavioural presets only (already in the rule above). It carries no personal data and no project context.
6. **Audit.** Each marketplace publish writes an audit record with the bundle hash and the enforcement check result (doc 48).

Link: the memory export format and its permissions are in doc 44 (section 4.x). The Soul export scope is in doc 33 (update note, 2026-11-13). Constellation memory governance is in doc 19 (section "Agent memory governance").
