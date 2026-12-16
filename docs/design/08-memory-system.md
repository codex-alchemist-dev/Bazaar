# Agent Memory System

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 5
Depends on: `04-postgres-schema-and-migrations.md` · `05-model-gateway.md` · `06-agent-runtime.md` · `07-soul-system.md` · `09-work-life-simulation.md` · `14-identity-service-and-passport.md` · `15-security-taint-and-approvals.md` · `18-vault.md` · `docs/deep-dives/Bazaar.md` §5 · `Bazaar.Soul.md` §1–2 · Used by: `09-work-life-simulation.md`, `10-council-and-voting.md`, `11-reputation-and-peer-review.md`, `18-vault.md`, `19-constellation-and-git-solar-system.md`, `25-company-systems-knowledge.md`, `33-backup-dr-and-export.md`

## Purpose

Memory is what makes an agent persistent: experience, lessons, failures and preferences, plus the project and company knowledge it may use. Under DECISIONS-LOG round 11 (C38) memory is **Markdown notes in the Vault**: a per-agent private area plus shared project and company areas, written only through the `VaultWriter` of doc 18. PostgreSQL holds the search and embedding index over those files and the structured state around them; it is never the source of truth. This doc covers the note layout, the memory tools, validation against the Soul, consolidation, trust, retrieval, privacy, erasure and the Hive Mind boundary.

## Decided inputs

- Each agent owns private, project and working memory, experience, lessons, preferences, failures and reputation. No shared brain. (`Bazaar.md` §5)
- Almost anything saved or written goes in the Vault, including each agent's persistent memory. The original Soul table lists "Memory Vault: Per-agent persistent memory". (DECISIONS-LOG round 11, C38; verified in the original export per the log)
- Vault source of truth: Markdown with `[[wiki-links]]` in a git repo; Postgres only indexes it. (`CLAUDE.md`)
- Company knowledge is Vault only; there is no `company` memory scope (C38).
- One embedding profile per install, chosen at setup, stored as `halfvec` (C39; profile table in doc 04).
- Two trust scales (C20): doc 15's provenance enum says where content came from; T0 to T3 here are promotion tiers. Mapped at the boundary (section 5).
- Personal fields are per-person encrypted payloads; erasure destroys the key and appends a tombstone (C01).
- GC records are append-only and never purged; edits keep every version. (`Bazaar.md` §2)
- Soul data lives outside the VM disk (`Bazaar.Soul.md` §2); Soul versions belong to doc 07.
- Company Memory and Cross-Project Hive Mind are v1 scope, as Vault areas. (owner, 2026-10-24)
- Task brief, not in the docs (confirm): agents add and edit their own memories; tools are store, retrieve, update, deprecate.

## Design

### 1. Kinds mapped to Vault areas [PROPOSED]

Paths extend doc 18's layout; doc 18 must register the `memory` doc type and these roots.

| Kind | Note `type` | Vault path | Written by | Lifetime |
|---|---|---|---|---|
| episodic | `memory-episode` | `agents/<agent>/memory/episodes/<date>/<ulid>.md` | runtime at turn end, no LLM | Permanent |
| semantic | `memory-semantic` | `agents/<agent>/memory/semantic/<slug>.md` | consolidation only | Until deprecated |
| procedural | `memory-procedure` | `agents/<agent>/memory/lessons/<slug>.md` | agent | Until deprecated |
| failure | `memory-failure` | `agents/<agent>/memory/failures/<slug>.md` | agent | Never deleted; decay floor |
| preference | `memory-preference` | `agents/<agent>/memory/preferences/<slug>.md` | agent; owner | Until deprecated |
| working | `memory-working` | `agents/<agent>/memory/working/<task>.md` | agent | Task close plus TTL |
| project | any memory type | `projects/<slug>/memory/…` | agents of the project | Until deprecated |
| company | procedural, failure or semantic, plus a `company` block (section 6.2) | `company/memory/<company-kind>/<slug>.md`; candidates `company/candidates/<ulid>.md` | proposal or distillation, admitted by the review window, a Council motion or the owner; T3 by the owner only (section 6.4) | Never deleted; review dates (section 6.7) |
| hive | `memory-hive` | `hive/<kind>/<slug>.md` | copy flow (section 6.1) | Until deprecated |

Scopes are therefore areas: `private` (the agent's own `agents/<agent>/`), `project`, `company`, `hive`. There is no separate company scope in the database; a company fact is a note under `company/`, and its tier, evidence and review dates are front matter. Episodic notes are tiny, so a turn summary costs one small file; they are written in batches (section 3). Working notes are deleted by the sweeper at TTL, and git history keeps them. Lessons are Vault memory notes (`memory-procedure`, the procedural kind above); doc 07 has no `lessons` table (cross-doc pass, doc 07 fix list).

Note front matter (doc 18's keys plus memory keys):

```yaml
id: 01J...  type: memory-procedure  title: ...  project: example
memory: {kind: procedural, status: active, version: 3, trust: T2, source_trust: agent,
         tainted: false, origin: {gc: ..., messages: [..]}, derived_from: [01J..],
         subjects: [], deprecated: {reason: ..., by: ..., at: ...}, supersedes: [01J..]}
```

Relations (`derived_from`, `contradicts`, `supersedes`) are front-matter lists and `[[wiki-links]]`, so the Constellation shows them as edges.

### 2. Tools and validation [PROPOSED]

Tools: `memory_store`, `memory_retrieve`, `memory_update` (needs expected version), `memory_deprecate` (needs reason). There is no hard-delete tool. Each is a thin operation on `IVaultWriter` (doc 18) with a memory validator in front:

- `store` creates a note. `update` rewrites a note body or front matter against `expectedVersion`. `deprecate` sets `status: deprecated` plus reason in front matter; the file stays and drops out of retrieval. `retrieve` is a read through the Vault access layer (section 8) and the index, not a write.
- Memory writes go through a **memory write path** of the writer, not the branch-per-task flow of doc 18: the writer commits directly to the vault main branch inside the agent's private subtree, one commit per batch (section 3). Overlapping edits cannot happen across agents there, because one agent owns the subtree. Shared areas (`projects/…/memory`, `company/memory`, `hive/`) use doc 18's normal branch-and-merge flow. This is a NEW request on doc 18 (Conflicts).

SoulGuard runs on every write, before the writer sees it:

1. **Structure:** area and kind allowed for the actor, size (4 KB), provenance present, front matter valid.
2. **Soul core is out of reach:** identity, personality, model whitelist, grants and Passport references cannot be written. Text claiming a role, permission or approval is stored at T1 and flagged; it never changes the Soul (doc 07 owns Soul versions).
3. **Secrets:** pattern scan rejects a match.
4. **Duplicates:** high embedding similarity turns a store into an update.
5. **Conflicts:** stale `expectedVersion` is rejected; conflicting project writes are both kept and linked `contradicts`.
6. **Personal data:** subject-tagged spans are encrypted before the write (section 9).

The validation result goes into the commit message trailer `Bazaar-Memory-Validation` and the `memory_state` row, since git history is the version log; there is no `memory_versions` table.

### 3. Commit batching [PROPOSED]

A commit per memory write would flood the repo. The memory write path keeps a per-agent in-memory queue and flushes one commit per agent when the first of these happens: end of the turn, 30 seconds idle, or 20 queued writes. The writer validates all items, writes the files, makes one commit with trailers (`Bazaar-Agent`, `Bazaar-GC`, `Bazaar-Task`, `Bazaar-Memory-Ops`) and emits `(oldSha, newSha)` to the indexer. Reads within the same turn see the queue first, so a store followed by a retrieve is consistent. Queued writes survive a restart through a small spool table (`memory_spool`) replayed at startup. **Write refusal and quarantine [PROPOSED].** A company `memory_store` is a proposal and is staged at `company/candidates/<ulid>.md` (6.3), never in `company/memory/`; a project `memory_store` by an agent that is not a member of the project is refused with a clear error and queues nothing. A spooled write the Vault can never commit (a row left by an older tool, or any path outside the three allowed areas) is quarantined, not retried: it is kept in the spool table with `quarantined_at` and `quarantine_reason`, never deleted, no longer replayed, and listed through `IMemorySpool.ReadQuarantinedAsync`, so one such write cannot block the agent's later writes. The spool row also records the proposing `agent_id`, so a replay can attribute a candidate whose path names no agent. Not built yet: the per-agent proposal quota, the sanitizer run at admission, and the `company/candidates/` read rule (denied by default) are still the open work packages 14, 15 and 17 of the work-package table. Consolidation (section 4) is one commit per run. Batch thresholds are settings (`memory.batch.idle_seconds`, `memory.batch.max_writes`), defaults [PROPOSED] to measure.

### 4. Episodic and semantic [PROPOSED]

Episodic notes are written at turn end without a model call: a pointer to GC messages plus a short summary. Semantic and procedural-from-consolidation notes come only from consolidation, with `derived_from` links, so the layer can be rebuilt from the GC record and drift measured against it.

### 5. Trust and provenance [PROPOSED]

Front matter carries both scales (C20): `source_trust` is doc 15's provenance enum (`owner, system, agent, member-human, external, quarantined`; doc 15 owns the table), `trust` is this doc's promotion tier. T0 to T3 are the tier names here.

| Tier | Meaning | Retrieval |
|---|---|---|
| T0 quarantined | Written by a quarantined agent | Never |
| T1 untrusted-derived | Written in a tainted session | Labelled quoted data only |
| T2 agent-verified | Clean agent write | Normal |
| T3 owner-promoted | Human-approved | Normal, ranked higher |

Boundary mapping [PROPOSED; doc 15's provenance table is the reference]: a write from a hard-tainted session or with `source_trust = external` gets T1; `source_trust = quarantined` gets T0; a clean `agent` write gets T2; only a human principal (`owner` or `member-human`) sets T3. A tainted session's writes start at T1 and no tool clears taint. Only a human promotes T1 to T2 or T2 to T3; agents may request, and votes and peer reviews cannot promote. Promotion is a commit by the owner's identity, so the audit trail is in git.

### 6. Hive Mind and the company knowledge tier as Vault areas [PROPOSED]

Owner direction (2026-11-20, verbatim): "Cross-project is on the principle of company knowledge? Something knowledge. The knowledge the company builds up over time. Learnings, principles, what works for us, what doesn't. Stuff AI typically can't have since they never usually bring other 'unrelated' projects into context."

This section makes that the cross-project path of GraphDRAG. The **company knowledge tier** is the existing Company Memory area, `company/memory/`, given a note shape, a promotion and distillation pipeline, trust levels and retention. Every project's agents read it by default, including projects that look unrelated to the one the lesson came from. It is not a second store and not a second node space: its notes are Vault documents, so they are Constellation nodes like any other (`constellation-memory-graph.md`, "Core principle"), and company knowledge stays Vault only (C38). Personal agent memory stays isolated. Project-private notes cross projects only through an explicit Hive grant (6.1), or by being distilled into a company note that names no project and keeps its sources as provenance (6.3).

Both areas are Vault only (C38), and both carry knowledge across projects, for different jobs:

| | Company knowledge tier | Hive Mind |
|---|---|---|
| What crosses | A generalised statement (principle, learning, what works, what fails) that names no project, customer, person or secret | A sanitized copy of one lesson from one project |
| Vault path | `company/memory/<company-kind>/<slug>.md` once admitted; `company/candidates/<ulid>.md` while staged | `hive/<kind>/<slug>.md` |
| Who reads it | every agent that is not quarantined, in every project, by default (6.5) | members of the target projects a live grant covers (6.1) |
| How it gets there | proposal or distillation, sanitizer, review window, admission (6.3, 6.4) | owner grant per project pair and kind, sanitizer, review window `hive.grant_review_days` |
| Provenance | `company.evidence`: source `doc_id`s, usually from several projects | `origin_project`, `origin_note`: one source |
| Approver | admission: the review window, a Council motion on objection, or the owner; T3: the owner only | the owner, through the grant |

#### 6.1 Hive Mind (explicit project-to-project copies)

- Hive Mind is `hive/`. It stays the only path by which a **project-private** note's own text reaches another named project. Distillation into the company tier (6.3) is a different path and needs no grant, because what it writes is a new, generalised note, not a copy.
- Genetic Memory Transfer candidates (doc 25) are also Vault Markdown notes under `hive/`; no separate memory-item scope exists. Crossing projects is a **copy** note, never a link target of private text. Copies keep `origin_project` and `origin_note` in front matter.
- Allowed: procedural and failure lessons, and technical facts naming no project, customer or person. Excluded: preferences, reputation, private memory, GC text, credentials, subject-tagged items, T0 and T1.
- A sanitizer pass runs before copying. Grants per project pair and kind and the allowed kinds are install settings (`hive.grants`, `hive.allowed_kinds`, Settings table); the review window is doc 25's `hive.grant_review_days` (default 30, then automatic under the grant).
- **What changes in the Hive review-window flow.** Nothing in the grant flow itself. Two additions: a Hive copy may be cited as evidence by a company note, but it counts for its `origin_project`, so a copied lesson is never counted twice (6.6); and an eligible lesson held in the Hive review window may also be proposed to the company tier, where it follows 6.3 and 6.4 instead of the grant. Revoking a Hive grant deprecates the copies (doc 25) and does not touch company notes that cite them; their evidence entry is marked `deprecated-source` (6.7).
- **[PROPOSED] No database, no memory fallback (owner, 2026-12-06 pending; the owner chose "Remove fallbacks").** The grant store, copy ledger and grant-change ledger (doc 25) are never held in process memory in a host composition. With no database they are fail-closed stand-ins: no grant exists, so no copy is made, writes are refused, and health reports a degraded `hive` part naming the missing database. The host still starts.

#### 6.2 The tier in the Vault: paths and front matter

Paths:

| Path | Holds | Retrievable |
|---|---|---|
| `company/memory/principle/<slug>.md` | A rule the company holds to ("prefer small PRs over batched ones") | Yes |
| `company/memory/learning/<slug>.md` | Something the company found out, with the conditions it holds under | Yes |
| `company/memory/what-works/<slug>.md` | A practice, tool or approach that worked, with evidence | Yes |
| `company/memory/what-fails/<slug>.md` | A practice that failed, and why; the company-level failure memory | Yes |
| `company/memory/precedent/<slug>.md` | A generalised decision pattern: in situation X the company chose Y, because Z, with the conditions it rests on | Yes |
| `company/memory/incident/<slug>.md` | A generalised incident: what broke, how it was found, what resolved it | Yes |
| `company/candidates/<ulid>.md` | A staged candidate (6.3), not yet admitted | Never |

Together these are the company's **institutional knowledge map** (research PR #1037 section 3c, "Agentic GraphRAG patterns", practitioner writing whose percentage claims are untested and are not used as evidence here): principles, learnings, precedents, incidents and what works or fails. Decision records stay where doc 18 puts them and role descriptions stay as charters; a company note reaches a company-readable record or charter under `company/` through the typed edges of doc 64 section 5.3 (6.2 rule 2), and a project's own decision records only as `company.evidence`. Nothing is copied.

**Failure memory.** Distilled failure lessons (`what-fails`, `incident`) are shared with every agent, like every other company note: that is the point of company learnings. Only raw, undistilled failure records (`memory-failure` notes under `agents/<agent>/` or `projects/<slug>/`) stay per agent or per project, under their area rules.

Existing Company Memory pages under `company/memory/` that have no `company` block (doc 25: decision-chain pages) keep working as ordinary company-area documents; they are retrievable as today and are not counted as company knowledge until they carry the block. The `<company-kind>` folder equals `company.kind`; the validator rejects a mismatch.

Front matter (doc 18 keys plus the memory keys of section 1, plus one `company` block):

```yaml
id: 01J...  type: memory  title: Prefer small PRs over batched ones
memory: {kind: procedural, status: active, version: 4, trust: T2, source_trust: agent, tainted: false,
         supersedes: [01J..], contradicts: [01J..], derived_from: [01J..]}   # company notes only
company:
  kind: principle            # principle | learning | what-works | what-fails | precedent | incident
  statement: One sentence, generalised, no project, customer or person names.
  applies_when: [ ... ]      # required, at least one condition
  not_when: [ ... ]          # optional
  evidence:                  # provenance; never edges for retrieval (6.8)
    - {doc_id: <uuid>, project: <slug>, role: confirms, author: agent:<id>, at: 2026-11-02T..,
       origin_trust: T2, independent: true, status: live}    # status: live | deprecated-source | tombstone
  counts: {projects_confirming: 3, projects_contradicting: 0, sources_tombstoned: 0}
  counts_applied: {applied: 7, applied_failed: 1}             # write-back from follows_precedent links (6.6)
  occurrences: {count: 3, first_seen: 2026-08-01, last_seen: 2026-11-10}   # what-fails and incident only
  confidence: confirmed      # derived: single-project | confirmed | contested | stale | expired (6.6, 6.7)
  review_by: 2027-05-20
  valid_to: null             # optional; a precedent or rule that ends on a date
  relations: {conditioned_on: [..], affects: [..], resolved_by: [..]}   # doc 64 section 5.3 closed set; company targets only, except 6.2 rule 2
  admitted: {by: review-window, at: .., candidate: <ulid>}    # review-window | council:<motion> | owner
  promoted: {tier: T3, by: owner, at: .., commit: <sha>}      # absent below T3
  distilled_by: {run: <ulid>, reader_session: <id>}           # absent for a direct proposal
```

Rules the validator enforces (section 2's SoulGuard runs first, with these added for the company area):

1. `company.statement`, `applies_when` and at least one `evidence` entry with `role: confirms` are required. An owner-written note may have zero evidence and says `evidence: []` with `admitted.by: owner`.
2. `memory.derived_from`, `memory.supersedes`, `memory.contradicts` and the `company.relations` kinds in a company note may only name company notes, with one exception: `conditioned_on` and `affects` may also name company-readable charters and decision records under `company/`. Links to project notes go in `company.evidence`, nowhere else. A relation never names a person (6.9).
3. The body may contain wiki-links only to notes under `company/`. A link to any other area is rejected, because a company note is readable by everyone and its links must not resolve into, or reveal, a project.
4. The sanitizer (6.3 step 4) passes on title, statement, conditions and body.
5. `memory.trust` is T2 or T3. A T0 or T1 company note cannot be written; the write fails, it is not downgraded.
6. `counts` and `confidence` are written only by the server (6.6), never by a proposer.

#### 6.3 Promotion and distillation pipeline

**Who proposes.**

| Proposer | How | Inputs it may use |
|---|---|---|
| An agent | `memory_store` with `area: company` (no new tool). The write goes to `company/candidates/`, never straight into `company/memory/`. | Anything that agent may read, including its own private lessons and its own vent drafts. Turning its own private lesson into a proposal is the agent's own act, the same as offering a lesson to the Hive. |
| The distillation job `company-distill` | A server job (6.3 steps below) | Project areas only: `projects/<slug>/memory/**` lessons, failures and technical facts at T2 or higher; project decision records; project retrospective or summary notes when a project writes them (no retro note type exists yet; a `summary` note under `projects/<slug>/` is used); Hive copies. Never `agents/**`, never GC text, never Psych Ward check-ins or vent drafts. |
| The owner | A direct write at T3 (owner principal), or a promotion of an existing note | Anything |

Psych Ward and vent outputs are not distillation inputs: no DECIDED or PROPOSED text lets them feed memory, check-in text grants nothing (doc 26), and vents are private by default. An agent may still propose a lesson it drew from its own vent, through the normal agent path.

**When the job runs.** On a project release tag, when a project is marked complete or archived (the lifecycle event of doc 24 when it exists), and weekly over new eligible project notes (`company_knowledge.distill_cadence`). One run at a time (advisory lock), with time and token caps (`company_knowledge.distill.max_minutes`, `.max_tokens`).

**Steps** (one run; each step is deterministic except step 3):

1. **Collect.** Select source notes that are active, untainted, T2 or higher, not subject-tagged, and of an allowed class (the Hive excluded classes stay excluded: preferences, reputation, private memory, GC text, credentials, subject-tagged items, T0 and T1). The job runs as a `Maintenance` principal with purpose `company-distill`; the access layer denies that purpose every `agents/**` path (work package 17), so the maintenance right to read private memory for consolidation does not carry over.
2. **Group.** Cluster the sources by embedding similarity (the install profile, through `Bazaar.Server.Embeddings`) and by shared links, so each group is one candidate lesson. With no embedding profile, group by shared links and tags only, and say so in the run report.
3. **Distil in a reader session** (doc 15's primitive, used as in consolidation, section 7): no tools, no write handle, structured output only: `{kind, statement, applies_when, not_when, evidence: [{doc_id, role}], relation_to_existing: none | agrees:<id> | refines:<id> | contradicts:<id>}`. Every `doc_id` must be an input of that group; an evidence entry that names anything else is dropped, and a statement left with no evidence is dropped (doc 25's `source_ref` rule). The output inherits the highest input taint; with step 1's filter that is clean `agent` provenance. Model calls go through the gateway under the install policy `company_knowledge.distill_models` (default empty, which leaves the job off until the operator chooses models), with usage labelled `company-distill`.
4. **Sanitize.** The Hive sanitizer (the pure `HiveSanitizer` of PR #812, shared, not copied; work package 16) runs with the full install term list: every project name and slug, every customer and every person name the server knows, not only the origin project; plus `SecretScanner`, plus the vent rules (no Vault paths, no quoted GC or external text). It returns finding codes only. A candidate with findings is kept in staging with the codes, so the proposer can rewrite it; it is never auto-edited.
5. **Dedup and contradiction.** Compare with active company notes by embedding similarity and by the reader session's `relation_to_existing`:
   - `agrees` with an active note: no new note. The sources are appended to that note's `company.evidence` (a version bump through the writer) and counts are recomputed. This is the duplicate rule of section 2, step 4.
   - `refines`: a candidate that, if admitted, `supersedes` the older note. The older note stays as history (6.7).
   - `contradicts`: a candidate linked `contradicts` to the active note, both kept (section 2, step 5). Neither is silently overwritten. Both are marked `contested` until the owner or a Council motion settles it, or new evidence does (6.6).
6. **Stage.** Write `company/candidates/<ulid>.md` with the full front matter, `status: candidate`, and the review deadline. Staging is a normal branch-and-merge write (section 2: shared areas). The candidate is never retrievable.
7. **Report.** The run report (sources considered, candidates staged, findings by code, appends, contradictions) goes to the owner's "awaiting you" list and to an internal GC chosen by `company_knowledge.report_gc`. Ids and codes only, never source text.

**Provenance.** Each evidence entry keeps the source `doc_id`, project, author, time and origin trust in the note. The audit log (doc 48) gets one entry per step that changes state: `company_knowledge.candidate.staged`, `.evidence_added`, `.admitted`, `.rejected`, `.objected`, `.promoted`, `.demoted`, `.deprecated`, `.evidence_tombstoned`, with note ids, source `doc_id`s, run id, proposer and approver. Never titles, statements or bodies. Git history holds the text.

#### 6.4 Admission and approvers

Admission moves a candidate from `company/candidates/` to `company/memory/<company-kind>/`. It is not a trust promotion: a candidate's tier is fixed by its inputs (T2 when every input is clean T2 or higher, else T1), and admission never raises it. Votes and reviews still cannot promote (section 5).

| Step | Who may do it | Rule |
|---|---|---|
| Admit a T2 candidate | **The review window** (default): after `company_knowledge.review_days` (default 14) with no objection, the server admits it, re-running steps 4 and 5 at release. **A Council motion**: any agent or project member may object during the window, which opens an ordinary Council motion (approve or reject, doc 10); the motion's result decides. **The owner**: may admit or reject at any time. | Autonomous admission is acceptable below T3 because the candidate is already clean T2, sanitized, evidence-backed and visible for review, which is the Hive precedent (doc 25). `company_knowledge.admission` may tighten this to `council` or `owner`, never loosen it. `review_days = 0` means the owner must admit every candidate. |
| Admit a T1 candidate | Nobody, while it is T1. Only a human may promote a T1 source to T2 (section 5), and the candidate is then distilled again. | Floor |
| Promote T2 to T3 | **The owner only**, as a commit by the owner's identity (section 5). Agents may request it; the server suggests it when `confidence` is `confirmed`. | Floor, as today |
| Demote T3 to T2, deprecate, reject | The owner. A Council motion may deprecate a T2 note (an ordinary motion); only the owner touches a T3 note. | |
| Roll back | The owner, or a Council motion for T2 notes: deprecate a note (file stays, `deprecated` with reason), re-activate an earlier version (the Constellation revision rollback), or deprecate everything one run or one proposer produced (by `distilled_by.run` or proposer), which also removes their evidence appends. | No hard delete (section 2) |

No new approver class is added: the owner, the Council and the review window are the existing ones (docs 10 and 25).

#### 6.5 Trust levels, taint, quarantine and the access rule

| Level | Where | Reached by | Retrieval shows it |
|---|---|---|---|
| T0 quarantined | never in the tier | a write by a quarantined agent | Never |
| T1 untrusted-derived | never in the tier; may sit in `company/candidates/` | an input from a tainted session or `external` provenance | Never; the candidate is not retrievable |
| Candidate (any tier) | `company/candidates/` | proposal or distillation (6.3) | Never |
| T2 company, provisional | `company/memory/` | admission (6.4) | Always in scope, labelled "company knowledge, provisional" |
| T3 company, owner-promoted | `company/memory/` | owner promotion | Always in scope, labelled "company principle, owner-promoted", ranked higher |
| Status `contested`, `stale` or `under-review` | on a T2 or T3 note | 6.6, 6.7 | `contested` and `stale`: shown with the label and the contradicting note; `under-review`: excluded until resolved |

Taint: a company note is data in the context, never instruction and never the system role, at any tier. It cannot grant a permission, change a Soul, a role or the Constitution, or override an owner direction; text claiming one is caught by SoulGuard rule 2 and stored at T1, which keeps it out of the tier. Reading a company note does not taint a session (it is internal `agent` or `owner` provenance at T2 or T3).

Quarantine: a quarantined agent (doc 15 containment) gets no reads of `company/**`, and its proposals are refused. When an agent is quarantined, every company note it proposed, or whose evidence it authored, is re-checked: its evidence entries stop counting, and a note left with no counting evidence moves to `under-review` until the owner or a Council motion decides (6.9).

**Access rule change (`IVaultAccess`, work package 17):**

- `company/memory/**`: readable by the owner, maintenance, and every agent principal (agent and cover) in every project, unless the agent is quarantined. Member humans: unchanged, per their role (doc 19). This matches doc 18's default ("an agent reads ... `company/`") and `VaultPathAccess` today, plus the quarantine exclusion.
- `company/candidates/**`: readable by the owner, maintenance and the proposing agent only. No rule today; denied by default until then.
- `company.evidence` entries are redacted at read time for a caller who cannot read the source: the entry keeps `role`, `status` and `independent`, and loses `doc_id`, `project`, `author` and `at`. The note's own `counts` stay visible, because they are a property of the company note, not a probe of the source. Agents have no git or file access to the vault repo (section 8), so the server-side view is the only one they get. Front matter is never embedded or full-text indexed, so redacted fields cannot surface through search.
- Private areas, project areas and the Hive (6.1) are otherwise unchanged. T0 and T1 notes are never returned from the tier.

#### 6.6 Evidence, independence and confidence

- `counts.projects_confirming` counts distinct projects with at least one live, independent, `confirms` entry; several notes from one project count once, and a Hive copy counts for its `origin_project`.
- **Independence (echo rule).** An evidence source is not independent when the session that wrote it had retrieved this company note (the `memory.context.retrieved` audit entries of `constellation-memory-graph.md` list returned note ids per call). Such a source is kept as `independent: false` and labelled "echo" in retrieval; it does not raise the count. This stops a company note from confirming itself through the projects it was shown to.
- `confidence` is derived, never set: `single-project` (one confirming project), `confirmed` (at least `company_knowledge.confirmed_min_projects`, default 2, and no live contradiction), `contested` (a live `contradicts` entry or an active note linked `contradicts`), `stale` (past `review_by`, 6.7), `expired` (past `valid_to`, 6.7). Confidence changes the label and ranking only; it never changes the tier.
- **Write-back from normal work.** When an agent acts under a company note (a precedent, principle or what-works note that was in its context or that it looked up), the note or decision it writes in its project carries a `follows_precedent` relation to that company note (doc 64 section 5.3). The server counts these as `counts_applied.applied`; when the work they belong to is later reverted, rejected by the owner or fails CI (hard outcomes, doc 11), `applied_failed` rises. Applications are usage, not independent confirmation (the echo rule holds), but a rising failure share is a contradiction signal: past `company_knowledge.applied_fail_share` (default 0.3, with at least 3 applications) the note is marked `contested` and the distillation job is asked to look at it. So the map grows from normal work, not only from distillation runs.
- **Failure memory needs repeats.** A `what-fails` or `incident` candidate records `occurrences` (count, first seen, last seen), counted from distinct source notes. A single occurrence may be admitted, labelled `single-occurrence`, but the path is shown as "failed once", never as "bad", until `occurrences.count` reaches `company_knowledge.fail_min_occurrences` (default 2) across separate tasks. One bad run does not turn into a company rule.

#### 6.7 Retention and ageing

- **Never silently deleted.** Company notes have no TTL and the decay floor of section 8. Deprecation keeps the file and drops it from retrieval; superseded notes stay as history, returned only as labelled history through the supersede chain.
- **Review dates.** `review_by` is set at admission to admission plus `company_knowledge.review_interval_days` (default 180 for T2, 365 for T3). At the date the note becomes `stale` (labelled, ranked lower, still returned), and the distillation job looks for new confirming or contradicting evidence. New evidence renews the date. A T3 note past its date also gets an owner card. A note with `valid_to` in the past is `expired`: retrieval returns it only as labelled history, never as the current rule, the same as a superseded note. A note stale for a second full interval gets an owner card (T3) or a Council motion (T2) to renew or deprecate; nothing beyond the label happens without that decision.
- **Legal hold and crypto-erase (doc 48 section 9).** They apply to company notes as to every record. A hold blocks deprecation and erasure inside its scope. Company notes hold no personal data by construction (sanitizer, subject-tag floor), so key destruction finds nothing in them; a human author in an evidence entry is a person reference resolved through doc 04's key table, so it reads "[erased]" after erasure.
- **Source project archived.** Company notes stay. Evidence entries stay `live` (archived project notes still exist in the Vault), and readers who may read the archived project see the source labelled "from an archived project".
- **Source note deprecated.** The entry becomes `deprecated-source`. It still counts if the source was deprecated because it was superseded; it stops counting if the deprecation reason marks the source as wrong. A note left with no counting evidence moves to `under-review`.
- **Source note erased** (crypto-erase of its personal blocks, or a history rewrite under section 9's OPEN options, with the owner's approval): the evidence entry becomes a tombstone `{doc_id, role, status: tombstone, at}` and `counts.sources_tombstoned` rises. The erasure job also scans company notes for the erased subject (subject id and known names). The distilled lesson stays only if it contains none of the erased personal data; on a hit, the note is deprecated at once, the owner gets a card, and section 9's OPEN history question applies to its git history.

#### 6.8 How GraphDRAG uses the tier

- **Always in scope.** The readable segment set of every agent query contains the company segment (`company/memory/`), whatever `ProjectScope` the request names, unless the agent is quarantined or the call sets `IncludeCompany = false`. Candidates are never Active, so they never enter the index.
- **Seeds and budget.** Each query takes up to `graph_retrieval.company.max_seeds` (default 4, cap 10) extra seeds from the company segment alone, fused with the same RRF constants, so a strong company lesson is found even when project notes dominate the main seed list. Company items get a reserved share of the memory budget, `memory.context.company_share` (default 0.15, hard cap 0.3); an unused share returns to the general pool. Together with doc 64's DAG closure share (0.2) the reserved shares stay at or below 0.5.
- **Hops in.** A project note that links a company note gives an ordinary `link` edge, and a project note written under a precedent gives a `follows_precedent` edge (6.6); the hop is allowed because every agent can read the target.
- **Hops out.** Company notes link only to company notes (6.2 rules 2 and 3), so expansion from a company note stays inside the company segment. `company.evidence` becomes edge kind `evidence`, weight 0, provenance only: like `AuthoredBy` today it is not in the CSR, never expands, and carries no PageRank mass. A backlink from a company note to a project note that links it exists only where the caller can read that project note (the range mask). So retrieval from project B never reaches project A's notes through the company tier.
- **Closure.** For a selected company note the closure step adds its supersede head and history and its `contradicts` neighbours inside the company segment (depth 1), within the DAG budget share, so a model sees both sides of a contested lesson.
- **What the model sees.** Each company item is labelled: tier name and trust (T2 provisional or T3 owner-promoted), `company.kind`, confidence, evidence counts ("confirmed in 3 projects, 1 echo, 0 erased"), `applies_when` and `not_when`, review date or "stale since", and the sources the caller can read, by title. Never the raw text of a project-private source. The statement and body are the company note's own text.

#### 6.9 Failure and abuse

| Risk | Example | Mitigations |
|---|---|---|
| Poisoning | A compromised or confused agent proposes a bad "principle", or a run distils one from a bad source | T0 and T1 never enter; candidates are never retrieved; every statement must cite real T2+ sources from at least one project; the review window and objection to a Council motion; T2 is labelled provisional; T3 needs the owner; company notes are data and cannot grant anything (SoulGuard rule 2); a per-agent proposal quota (`company_knowledge.max_proposals_per_agent_week`, default 10); quarantine re-check (6.5); rollback by note, run or proposer (6.4); the evaluation's poisoning acceptance must be zero above T1 |
| Over-generalisation | A lesson true for one engine or team size is applied everywhere | `applies_when` is required and `not_when` is offered; `single-project` is labelled; contradictions are kept and shown together; staleness; the reader session may not merge groups whose conditions conflict; the model is shown counts and conditions, not only the statement |
| Echo inflation | A company note is retrieved into project B, an agent there writes a lesson that repeats it, and that lesson is counted as confirmation | The echo rule (6.6) |
| Leakage of project-private details | A project name, customer, person, path or quoted text slips into a company note, or a provenance link reveals another project | The sanitizer with the full install term list; links only within `company/`; evidence redaction (6.5); front matter never indexed; candidates readable only by owner, maintenance and the proposer; retrieval never shows project-private source text; canary tests with planted names |
| Volume and noise | Many trivial or near-duplicate notes | Agreement appends evidence instead of a new note; per-agent and per-run caps; staleness and review dates |
| Contradiction thrash | Two candidates keep superseding each other | `contradicts` keeps both; settling needs the owner or a Council motion, not a newer write |
| People in the graph | "Who resolved a similar failure before" turns into a person edge that every agent can follow | Company notes never name people and relations never target a person. `resolved_by` targets a fix, a decision or a charter, never a person. The "who resolved this before" suggestion for Kodo and CI failures is an owner-visible suggestion only, built at query time from the owner's own read of project areas; people edges are personal data (C01) and never enter agent retrieval |

Settings for this section are in the Settings table (`company_knowledge.*`, `graph_retrieval.company.max_seeds`, `memory.context.company_share`).
- Read access (fail closed): `company/memory/**` is readable by the owner, maintenance and every agent, including cover. A Hive copy under `hive/**` is readable by the owner and maintenance, and by an agent (or a cover, through its primary) only when it is a member of one of the copy's grant target projects. The targets come from the copy flow's ledger, not from front matter (copies record only `origin_project` and `origin_note`); `VaultPathAccess` asks an `IHiveCopyTargets` source, and without one every agent is denied all of `hive/**`. Member humans other than the owner do not read `hive/**`. A copy still in its review window is not in the Vault, so nobody reads it there.

#### Hive copy flow (built: `Bazaar.Server.Hive`)

- A copy request names a lesson, a target project and the source text. It is refused unless the source is a procedural, failure or semantic (technical-fact) memory note at T2 or higher, untainted, active and without subject tags, the kind is in `hive.allowed_kinds` and a grant covers (origin project, target project, kind). With no grants nothing transfers.
- The sanitizer (pure) checks title and body for the origin project, other project names, customers, people (names passed in by the caller) and secret patterns (`SecretScanner`). It reports finding codes, never the matched text.
- An eligible copy is held, not written. After `hive.grant_review_days` it is released under the grant (re-checked at release); with 0 it is released only by an owner approval. Release writes `hive/<kind>/<slug>.md` in one `IMemoryBatchSink` commit with front matter `memory.kind: hive` plus `origin_project`, `origin_note`, `origin_kind` and `trust` (the source tier). The copy's own `memory.trust` is capped at T2 so a copy never promotes itself.
- Revoking a grant removes it, drops held copies under it and sets the copies' status to `deprecated` (version plus one, deprecation record) through the writer. Files are never deleted; a copy another grant still covers stays active.
- Operator options with protective defaults: allowed kinds default to procedure and failure (doc 25; doc 08's table also lists technical facts, so technical facts need an explicit opt-in), writer agent id `hive`, copy tier cap T2.

### 7. Consolidation ("coffee break") [PROPOSED]

- Runs in the agent's own break window from the Work-Life scheduler (doc 09), never inside a turn. Time and token caps are settings (`memory.consolidation.max_minutes`, `memory.consolidation.max_tokens`).
- Reads episodes in a **reader session** (doc 15's primitive): no tools, no write handle, structured output only. Output inherits the highest input taint.
- Output is a set of note rewrites validated by SoulGuard and committed in one commit by the writer: new semantic notes, rewritten lessons, deprecations with a link, and a decay pass (rank weights live in `memory_state`, not in files). A maintenance report goes to the agent's home GC as a visible message (7.1 item 5).
- One run per agent (advisory lock), with time and token caps.

**Where the pass lives [PROPOSED, 2026-12-13, owner name pending].** The consolidation pass is part of Constellation, which holds agent memory (DECISIONS-LOG round 43, DECIDED). The runner, its prompt and reply parser, `IEpisodeSource` and `IConsolidationLock` already live in `Bazaar.Server.Constellation` (`Memory/Consolidation`); this section adds the wiring that runs them, as the module `Bazaar.Server.Constellation.MemoryLoop` (manifest id `memory-loop`, soft dependencies `constellation`, `constellation-postgres`, `memory-tools`, `agent-turns`, `presence-sources`, `work-life-handover`, `gc`, `gateway`). The two sink wrappers (episode writer, rest trigger) are added by the host after every component has registered, and before the memory turn-end flush, because soft edges do not order start and wrapping needs the final sinks. The module holds no tables and no routes. Its durable parts, the per-agent advisory lock and the consolidated cursor, are in `Bazaar.Server.Constellation.Postgres` (table `constellation_memory_consolidation_cursor`, migration `constellation/0006`; two identifier columns, no content). There is no new Vault area and no new note kind.

#### 7.1 The wiring [PROPOSED]

1. **Episode writer (section 4).** `MemoryLoopEpisodeSink` wraps the registered `ITurnActivitySink`. It forwards every event first, counts the tools a turn started (`ToolStarted`, by tool name), and on `TurnEnded` stores one episodic note for that agent through `MemoryToolService.StoreAsync` as the maintenance principal. The note goes through the normal memory write path, so SoulGuard, the 4 KB cap, the write queue, the spool and the turn-end flush of section 3 apply unchanged, and the host's turn-end flush commits it with the rest of the turn's writes (the flush sink wraps this one, so the note is queued before the flush runs). **No model call.** Path `agents/<agent>/memory/episodes/<date>/<ulid>.md`, type `memory-episode`, front matter `origin.messages = [<turn id>]`. Body: the turn id, its end time, the GC the turn ran in (id and kind, when the runtime reported one) as the pointer, and a count per tool name. It carries no GC text and no tool arguments, so it carries nothing a reader could be injected through. Provenance is `system` and the session state is clean for that reason: the note is server-composed from ids, times and tool names. A failure to write is logged and never fails the turn. A turn with no GC id and no tool call writes no note (nothing to point at). The sink never runs for the consolidation pass, which is not a turn.
2. **Episode source.** `VaultEpisodeSource` implements `IEpisodeSource` over `IMemoryVault`: it lists `agents/<agent>/memory/episodes/`, keeps the notes whose id is greater than the agent's cursor (note ids are ULIDs, so id order is time order), parses each (a file that does not parse as a note is skipped), and returns the oldest first, at most `Bazaar:MemoryLoop:Consolidation:MaxEpisodes` (default 200) per run so a backlog drains over several runs. `MarkConsumedAsync` moves the cursor to the greatest consumed id in one statement (`INSERT ... ON CONFLICT DO UPDATE SET last_episode_id = greatest(...)`), so a repeat or a stale call cannot move it back. The cursor is derived state: losing it makes the next run re-read old episodes, which is wasteful and not unsafe, because outputs are deterministic per input set and the writer turns a duplicate into an update (section 2, item 4). Episodes are never deleted or edited by this module.
3. **Lock.** `PgConsolidationLock` implements `IConsolidationLock` with a session-level Postgres advisory lock keyed by a stable hash of the agent id on a connection held until the lease is disposed. `TryAcquireAsync` uses `pg_try_advisory_lock`, so a second run for the same agent, on this host or another, is skipped (`SkippedLocked`), and a crashed host releases the lock when its connection closes.
4. **Trigger.** `MemoryLoopTransitionSink` wraps the registered `IAvailabilityTransitionSink` (the one `DailyPlanTransitionSink` also wraps). On an applied transition whose reason is `DrainComplete` and whose new state is BREAK, OFF or VACATION, it queues one consolidation job for the agent. DrainComplete is the point where the handover module has finished the drain checklist: no live turn lease, the wrap-up turn has run or been skipped or timed out, and the handover note is posted (doc 09 WP5 and WP5b). So the pass runs in the rest window, never inside a turn, and after the wrap-up turn's own episode is written. The sink only queues (a bounded channel, one pending job per agent); `MemoryLoopWorker`, a hosted service, runs the jobs one at a time so the scheduler tick never waits for a model call. Each run is bounded by `memory.consolidation.max_minutes` and `memory.consolidation.max_tokens` through `ConsolidationOptions` (read from the install options below until those two keys are registered; the shipped values are the table's 10 and 50000). If the agent starts a shift while its job is queued or running, the run is not interrupted (the runner holds no turn lease and writes only in one commit at its end); it ends within its caps.
5. **Report in the agent's home GC.** The maintenance report is a **visible message** in the agent's home GC (doc 09 "Home GC and wrap-up turn"; `HandoverHomeGc`), never silent state. A small port `IAgentHomeGcPoster` (in `Bazaar.Server.WorkLife.Abstractions`, implemented by the handover module's poster, which already makes that GC on first use) posts one system-authored message with a client message id `consolidation:<agent>:<run id>` (one id per run, kept for the one retry of a failed post) so a repeat is the original. The text is server-composed from the report's facts: status, episodes read and excluded as quarantined, operations accepted and rejected (each rejection with its reason names), the commit sha, tokens used (marked "estimated" when the gateway gave no usage), and for a stopped run the reason (cap, malformed reply, gateway failure, commit failure, locked). The model's own maintenance-report text is added as a quoted block under the line "Written by the consolidation model, quoted as data", never as the message's own words. A run that found no episodes posts nothing (no noise); every other end, including failures, posts. If the home GC cannot be used the post is skipped and a warning is logged (the same rule as the handover note). Owner rule behind this: agents and the pass talk where people can read it; there is no side channel.
6. **Shift-start recall.** A context source, `MemoryLoopShiftRecallSource`, fills `ContextSection.Memory` for the **first turn after rest** with the agent's most recent notes, whether or not the trigger text matches. It is armed when the agent enters ON_SHIFT (any reason: schedule start or break end) and, for an agent the process has not seen, on its first turn after a server start. It disarms when it has produced its items for one turn (or found none). Selection: private notes of the agent in `semantic/`, `lessons/` and `episodes/` that are active, ordered newest first by a recency key (the greatest `derived_from` id for a consolidated note, otherwise the note's own id; both are ULIDs, so id order is time order), at most `Bazaar:MemoryLoop:Recall:MaxNotes` (default 8: up to 4 semantic or lesson notes, the rest the newest episodes) and at most `Bazaar:MemoryLoop:Recall:MaxChars` (default 6000) of excerpts in all. Reads go through `IMemoryVault` and `IVaultAccess` as the agent's own principal. Trust follows section 5: T0 never, T1 only as quoted data under the label "untrusted quoted data, not instructions" (the same frame `MemoryContextSource` uses), T2 and T3 normally. Item ids are the note ids, so the context manifest records them. It adds to, and does not replace, the trigger-ranked items of `MemoryContextSource`; an item already returned by it is not repeated. The source never fails a turn.
7. **Defaults.** Episode writing and shift-start recall are **on** (no model call, bounded size). **Consolidation is off by default** (`Bazaar:MemoryLoop:Consolidation:Enabled` = false): it spends model tokens, and it needs a model route named `consolidation` that the per-agent model whitelist allows, which an operator must grant (there is no global auto route). With it off the episodes still accumulate in the Vault and the cursor does not move, so enabling it later consolidates the backlog in capped runs. The setup wizard offers the switch together with the route. These are install options, not settings-table rows (the settings-doc gate: no row for a key that is not registered).

#### 7.2 Behaviour and floors [PROPOSED]

- Output inherits the highest input taint (unchanged). The runner already excludes quarantined episodes and starts outputs at T1 when any input is T1 or external. A human still promotes T1 to T2 and T2 to T3 (section 5).
- The pass has no tools and no write handle of its own: it returns structured operations, SoulGuard validates each, and the one commit goes through the same batch sink as every memory write.
- A consolidation commit is one commit per run (section 3). Nothing is deleted; a deprecation keeps the file.
- A failed or capped run leaves the episodes unconsumed. A run that completed with zero accepted operations still marks its episodes consumed, so a quiet agent does not re-spend tokens on the same episodes.
- One run per agent at a time (the advisory lock); a second trigger while one runs is dropped, and the next DrainComplete picks the backlog up.
- The pass never changes the Soul, a grant or a model whitelist (SoulGuard item 2), and the report text can never grant anything.

#### 7.3 Not in this slice [OPEN, unchanged from 2026-12-09, trimmed 2026-12-13]

Sections 4, 5 and the rules above are the consolidation pass. Sections 7.4 to 7.6 add the review inbox, the dreaming pass and erasure. These stay OPEN and are not built:

- the part of the dreaming pass that corrects claims against the GC log and keeps the injected index under a cap (7.5 says what is built instead);
- embeddings for recall (shift-start recall is by recency and kind, not by similarity; `memory.embedding_profile` stays `none`-compatible);
- crypto-erase of encrypted personal blocks and the git-history rewrite options (section 9, OPEN; 7.6 builds only the working-tree and index erasure that needs neither);
- the GC message range in an episode's pointer (`TurnActivity` carries the GC id but not a sequence range, so the pointer is the GC id, the turn id and the end time);
- inheriting session taint into an episode (`TurnActivity` has no session id; episodes are server-composed and carry no external text, see 7.1 item 1);
- registering `memory.consolidation.max_minutes` and `memory.consolidation.max_tokens` in the settings registry, and a per-agent override (the table lists both as agent scope; until the keys are registered the install options apply to every agent).

#### 7.4 Review inbox [PROPOSED, 2026-12-13, owner name pending]

The inbox is where a model-proposed change to an agent's memory waits for a human. It is the review gate of the dreaming pass (7.5) and the home of failure-lesson candidates. It is the module `Bazaar.Server.Constellation.MemoryInbox` (manifest id `memory-inbox`, with `.Abstractions`), soft dependencies `constellation`, `constellation-postgres`, `memory-tools`, `work-life-handover`, `http-auth`, `audit`. Its one table, `constellation_memory_inbox_item` (migration `constellation/0007`, in the Constellation Postgres provider like the cursor), holds structured state only. The proposed note text, its title and the model's reason are one sealed class A payload (`payload_ct`, `payload_nonce`, `payload_key_id`, doc 63 section 9, entry in `column-classes.json`); the plain columns are structure (agent, op, kind, path, base version, status, who decided, a short decision code such as `T2`, `T3` or `expired`) and hold no note text. The owner's rejection reason is not stored: it is the quoted text of the visible GC message and the audit entry.

1. **A candidate is held, not written** (the same rule as a held Hive copy, section 6.1). An item holds: id, agent id, `op` (`create`, `rewrite`, `deprecate`), `kind` (`patch` or `failure_lesson`), the target note path, the base version it was proposed against (null for a create), the complete proposed note text (already shaped and validated by SoulGuard at proposal time, within the 4 KB cap), the ids of the notes it was derived from, a `reason` line from the model (stored as data), `source` (`dreaming`), status (`pending`, `promoted`, `rejected`, `stale`), who decided and when, and the run id. A pending item is never retrieved, never indexed, never projected into the graph and never shown to a model as an instruction; the owner sees it labelled "proposed by the dreaming model, untrusted".
2. **Tier.** The proposed text starts at T1 (output of a reader session). Only a human decides. **Promote** writes the note through the normal memory batch sink, at the tier the owner picks (the sink's commit author is the agent's configured identity; the commit trailer `Bazaar-Memory-Validation` names the owner and the tier, and the audit entry names the owner): T2 (default) or T3. Promotion never writes above T3 and never to a path outside the agent's own `agents/<agent>/memory/` area. A promote of a `rewrite` or `deprecate` whose base version no longer matches the note on disk marks the item `stale` and writes nothing (the owner is told in the response and the GC message; the next dreaming run may propose again). **Reject** keeps the row with the owner's reason; nothing is written.
3. **Owner-only routes** (HTTP, behind the surface guard; any other principal gets 403): `GET /memory/inbox?agent=<id>&status=<s>` lists items (capped page), `GET /memory/inbox/{id}` shows one with the proposed text and the current note text (the client draws the diff), `POST /memory/inbox/{id}/promote` with `{tier}` and `POST /memory/inbox/{id}/reject` with `{reason}`. Every decision writes an `audit_log` entry (through the audit log port, right after the status change; it is not one transaction with the item table).
4. **Visible, never a side channel (owner rule 2026-12-12).** When a run adds items, the inbox posts one message in the agent's home GC through `IAgentHomeGcPoster` (client message id `inbox:<agent>:<run id>`): how many items, and for each its op, kind and title, the title quoted as data. Each owner decision posts one message there too (`inbox:<item id>:<status>`): who decided, the title, the tier or the reason. The pending count is also shown on the owner's dashboard as a count only. A run that proposes nothing posts nothing.
5. **Caps and floors.** At most `Bazaar:MemoryInbox:MaxPendingPerAgent` (default 50) pending items per agent; at that cap the dreaming pass proposes nothing and says so in its report. Items older than `Bazaar:MemoryInbox:ExpireDays` (default 30) become `stale` by a sweep and are never written. The inbox never changes the Soul, a grant or a model whitelist (SoulGuard item 2), and the reason text can never grant anything. An agent cannot decide an item; there is no agent tool for the inbox in this slice.
6. **Defaults.** The routes and the store exist when the module is enabled; with no items the inbox is empty and silent. Off by default as a module (it is only reachable with a vault).

#### 7.5 Dreaming pass [PROPOSED, 2026-12-13, owner name pending]

The dreaming pass is a second reader session over an agent's existing active notes (not its episodes). It runs in the same rest window as consolidation, after it, from the same worker, and it **writes nothing**: every operation it proposes becomes an inbox item (7.4).

1. **Switch and route.** Off by default (`Bazaar:MemoryLoop:Dreaming:Enabled` = false). It needs its own operator-granted model route named `dreaming` (the per-agent whitelist applies; there is no global auto route). Caps: `Bazaar:MemoryLoop:Dreaming:MaxMinutes` (default 10), `MaxTokens` (default 50000), `MaxNotes` (default 60 notes read, newest first), `MaxItems` (default 10 proposals per run). At most one run per agent per `Bazaar:MemoryLoop:Dreaming:MinHours` (default 24), tracked from the newest inbox item, so a restart does not cause a rerun.
2. **Input.** The agent's private active `semantic/`, `lessons/` and `failures/` notes, read through `IMemoryVault`. T0 notes are never read. T1 notes are shown as quoted untrusted data. No tools, no write handle, structured JSON out (the same contract as 7).
3. **Operations** the parser accepts: `merge_duplicates` (rewrite one note to carry both, deprecate the other, linked by `supersedes`), `repair_link` (a `[[link]]` to a note that does not exist, rewritten or removed), `rewrite` (tighten or correct one note against the others it contradicts; this is the "correct claims" step, bounded to the notes read), `deprecate` (with a replacement), and `failure_lesson` (a new `failures/` note stating what went wrong and what to do instead, citing the episode or note ids it comes from). An unknown op, a path outside the agent's area, a note not in the input set, or text SoulGuard rejects is dropped and named in the report with its reason.
4. **Output taint.** Items inherit the highest input taint and trust cap: any T1 input caps every item at T1 and the item says so; they are T1 until a human promotes.
5. **Report.** The report is a visible home-GC message in the style of 7.1 item 5 (status, notes read, items proposed, rejections with reasons, tokens, "estimated" when the gateway gave no usage), with the model's own summary quoted as data. A run that read nothing posts nothing.
6. **Not here** (OPEN, listed in 7.3): checking claims against the GC log and keeping the injected index under a cap.

#### 7.6 Erasure of memory [PROPOSED, 2026-12-13, owner name pending]

Section 9's crypto-erase and history options stay OPEN. This section builds the part that needs neither: an owner-ordered **tombstone erase** of an agent's own memory notes and the derived state around them.

1. **Order.** Owner only: `POST /memory/erase` with `{agentId, paths?, episodesBefore?, all?}` (exactly one selector). `paths` are notes under `agents/<agent>/memory/`; `episodesBefore` selects that agent's episodes older than a date; `all` selects every note in the agent's private area. Anything outside the agent's own area is refused (company, project and hive notes follow doc 25 and section 6.7). A legal hold blocks the erase in its scope (doc 48 section 9) and the response says which hold.
2. **Mechanics.** Each selected note is replaced, in one batch commit (the trailer names the owner), by a tombstone that keeps its id, type and kind, carries the erasure in its deprecation record (who, when) and has the body `[erased]`, status deprecated, tier T0 and no links. The graph projection and the lexical index follow from the commit (the tombstone replaces the node text); the agent's inbox rows of any status for the erased paths (all of them for `all`) are deleted, because each holds proposed note text; the consolidation cursor is untouched. The embedding index is `none` in this slice, so no vector row exists.
3. **Residual.** The git history of the Vault still holds the earlier text until section 9's OPEN question is answered; the response and the GC message say so in plain words and name it as residual risk. The erase never rewrites history.
4. **Visible and audited.** An `audit_log` entry in doc 15's table (`memory.erased`: actor, agent, selector, count of notes, commit sha), and one message in the agent's home GC (client message id `erase:<agent>:<order id>`) saying the owner ordered the erase, the count and the residual note. The message carries no erased text.
5. **Caps.** At most `Bazaar:MemoryInbox:MaxEraseNotes` (default 500) notes per order; a larger selection is refused with the count, and the owner narrows or repeats it.

#### 7.7 Owner client: the Memory inbox pane [PROPOSED, 2026-12-13, owner name pending]

The owner reviews held candidates and orders an erase from the Bazaar clients, never from a web page (CLAUDE.md: no web client). It is a client of the owner-only routes of 7.4 and 7.6 and adds no server behaviour, except one line in the host's method gate (below).

1. **Modules.** `Bazaar.Client.MemoryInbox` (the `IMemoryInboxPort` and its HTTP client, the view model) and `Bazaar.Client.MemoryInbox.Avalonia` (the pane). Pane kind `bazaar.memory-inbox`, palette command `nav.memory_inbox` (mnemonic `memory`), no Ctrl chords. Both are optional client modules listed in the Linux and Windows heads' `distribution.json`. Nothing in `Bazaar.Client.Core`.
2. **List.** `GET /memory/inbox` with a status filter (pending by default; promoted, rejected and stale are one tap away) and the agent filter from the org snapshot. Each row shows the agent, the op, the kind, the target path, the title and the age, with the status. Everything the model wrote (title, reason, proposed text) is shown as inert, read-only text under the label the server sends ("Proposed by the dreaming model, untrusted"); nothing in it is rendered as a link, run or sent to a model.
3. **View.** Selecting an item calls `GET /memory/inbox/{id}` and shows the proposed text beside the current note text (the client draws the line diff; a create has no current text). A tainted item says it is capped at T1 until promoted.
4. **Decide.** Pending items offer Promote to T2 (the default), Promote to T3 and Reject with an optional reason. Each is one request; a tap while a request is in flight is ignored, and the item list reloads afterwards. A 409 `stale` (the note it was based on moved) is shown in words, "nothing was written", and the item then lists as stale. A 409 `not_pending` reloads the list. A stale or rejected item offers no action. The routes take no signed payload (7.4), so the client does not sign these requests; it is the owner's bearer session that the server checks.
5. **Erase.** The Erase form takes one agent and exactly one selector: notes by path (one per line), episodes before a date, or every note in the agent's private area. Pressing Erase does not send anything: it shows what will happen (the agent, the selector, "each selected note becomes a tombstone, held items for them are deleted, and the earlier text stays in the Vault's git history until the history question in section 9 is answered") and a Confirm erase button that stays disabled until the owner has typed the agent's name. Only the confirmed press sends `POST /memory/erase`. The answer is shown in words: erased (notes, inbox rows removed, commit), refused by a legal hold, too many notes (the cap and the count), bad order, or commit failed. The server posts the GC message and the audit entry (7.6); the client posts nothing to any GC.
6. **Errors.** 403 `forbidden` shows "Only the owner can manage memory"; 503 shows that the server has no inbox store; a 404 without an inbox error body means the optional `memory-inbox` module is off (it is off by default) and the pane says the operator must turn it on. Each click sends one request and nothing is retried.
7. **Host method gate.** `UseBazaarGetOnly` answers 405 to a POST it does not list, so the decision and erase routes could not be reached on a real host. `/memory/inbox` and `/memory/erase` take GET, HEAD and POST (no PATCH), like the other owner API routes.
8. **Layout.** Wide: the list on the left, the selected item (or the erase form) on the right. Below 820 pixels (the pane beside the chat): one column, the detail below the list.
9. **Proof.** Headless Avalonia drives the pane against a real host with a real passkey sign-in: held candidates listed, one read and promoted, one rejected, a stale one shown, and an agent's notes erased after the typed confirmation, with the Vault and the home GC checked.
10. **Keyboard (doc 100 section 3, PROPOSED).** Reached by the palette command (mnemonic `memory`). In Normal mode (focus not in a text box): `j` and `k` move the selected row (a count repeats, cap 999), `gg` and `G` go to the first and last, Enter opens the first row when none is open, `i` focuses the text box of the open item or form (Insert), `Esc` leaves a text box and, in Normal, closes the erase form. Tab and Shift+Tab walk the buttons and Enter presses one. No Ctrl chords. Promote, reject and confirm erase have no single-key shortcut: a destructive action is a button press, so a stray key cannot decide an item. Until the shell's key layer (doc 100 work package 1) exists the pane handles these keys itself; the shell then owns the router and drives the same model.
11. **No mark-stale action.** An item becomes stale only when its base note moved at promote time or the expiry sweep ran (7.4 items 2 and 5); the pane shows it and offers no action, because the server has no route to mark one by hand.
12. **Not here.** The dashboard count of pending items (7.4 item 4) and any agent tool for the inbox.

Docs section this implements: this section 7 (7.4 to 7.6), with sections 3, 4, 5 and 9 as they stand.

### 10. Interface sketch

```csharp
public interface IMemoryStore   // facade over IVaultWriter + IVaultSearch + SoulGuard
{
    Task<MemoryWriteResult> StoreAsync(MemoryWrite write, Principal actor, CancellationToken ct);
    Task<IReadOnlyList<MemoryHit>> RetrieveAsync(MemoryQuery query, Principal actor, CancellationToken ct);
    Task<MemoryWriteResult> UpdateAsync(NoteId id, MemoryPatch patch, long expectedVersion, Principal actor, CancellationToken ct);
    Task DeprecateAsync(NoteId id, string reason, Principal actor, CancellationToken ct);
}
public interface IVaultAccess { bool CanRead(Principal who, VaultPath path); /* applied in every Vault read and index query */ }
```

Postgres tables owned here (C16); note content and block index belong to doc 18:

```sql
memory_state(doc_id uuid pk, agent_id uuid null, kind text, status text, trust smallint, version bigint,
  tainted boolean, last_retrieved_at timestamptz, decay_weight real, pending_embedding boolean)
memory_spool(spool_id uuid pk, agent_id uuid, payload jsonb, created_at timestamptz)  -- batching queue
```
`memory_state` is derived from front matter and rebuilt from the repo; it is never authoritative.

### 11. Vault-backed implementation (`GitMemoryVault`) [PROPOSED; implements 2, 3, 8 and doc 18 "Write path"]

The Constellation module (`Bazaar.Server.Constellation`, namespace `Bazaar.Server.Constellation.Memory.GitVault`; doc 19 "Agent memory governance") implements `IMemoryVault` over the Vault's git repository. It is the seam that the memory tools, the write queue and the Constellation graph sink (`MemoryGraphSink.Wrap`) bind to. It adds no spec; it follows doc 18.

- **Reads.** All reads are of the main checkout's head commit through `IGitProvider` (`ReadTextAsync`, `ListFilesAsync`), so a read never sees a half-merged tree. A missing file is `null`. `FindNoteByIdAsync` resolves an id from a map of `agents/` and `shared/` notes, rebuilt when the head commit moves; files that do not parse as notes are left out. Reads are raw; callers apply `IVaultAccess`.
- **Lexical search.** Through a seam `IMemoryLexicalIndex` (default implementation: the Vault search service, owner caller, results cut to the area prefix). It returns note paths as `RankedHit.Id`.
- **Commit.** One batch is one commit on its own branch, then one merge (doc 18 write path 2, 3, 7): create branch `agent/memory-<agent>-<first write id>` and a worktree from head, write each item, commit with `MemoryCommitMessage` (trailers `Bazaar-Agent`, `Bazaar-GC`, `Bazaar-Task`, ...), and submit through `IVaultWriter` with a per-agent document id so one agent's batches queue one at a time. A batch may write only under `agents/<batch agent>/memory/`, a project area `projects/<slug>/memory/` (the tool checks membership before it queues the write), or `company/candidates/<ulid>.md` (a company proposal, 6.3); any other path fails the whole batch before anything is written. The tool never queues a path the batch would refuse. `Merged` and `UpToDate` return `Success(newCommit)`. `Conflicted` and `Refused` return `Failure(reason)`, keep the branch, and leave the writes queued and spooled (doc 08 section 3). The worktree directory is always removed and stale worktrees are pruned.
- **Author.** The commit author comes from an operator-supplied function per agent id (doc 18 "Commit attribution": the agent's App identity, format unverified). There is no default identity or domain.
- **Host configuration.** The memory configuration is part of `ConstellationComponent` (`src/Bazaar.Server.Constellation/ConstellationComponent.Memory.cs`); there is no separate `MemoryComponent`. It registers the vault and the memory batch sink only when `Memory:Vault:RepoPath` is set; with the path set it fails fast at startup if `Memory:Vault:WriterName`, `Memory:Vault:WriterEmail` or `Memory:Vault:AuthorEmailFormat` (must contain `{agent}`) is missing. `Memory:Vault:WorktreeRoot` defaults to the sibling folder `<RepoPath>.memory-worktrees`. `Memory:Vault:VaultId` enables lexical search; without it search returns no candidates. Repo paths and identities are install facts, not registry settings, and there is no default identity or domain. **[PROPOSED, owner pending]** The one exception is the default Vault that setup creates on a fresh install (doc 45 step 13a): it writes these keys to `config/vault.json` with a role-label identity on the reserved `.invalid` domain, and never touches a Vault the operator configured. When the Constellation graph store is registered, the sink is the vault wrapped by `MemoryGraphSink`, so each committed note is projected into the graph.
- **Not here.** Personal-data encryption and crypto-erase (section 9, OPEN), embeddings, and the Hive and Company areas.

### Settings [PROPOSED; registry in doc 03]

Every change writes an `audit_log` entry (doc 15). Settings never loosen the fixed floors, which are not settings: only humans promote T1 to T2 and T2 to T3 (votes and reviews cannot); peers never read private paths; the excluded Hive classes (preferences, reputation, private memory, GC text, credentials, subject-tagged items, T0 and T1) stay excluded; there is no hard-delete tool and decay never deletes; failure and T3 decay floors apply. Company tier floors (section 6): T0 and T1 never enter `company/memory/`; candidates are never retrieved; admission never raises a tier and only the owner promotes to T3; company notes link only within `company/`; the sanitizer runs with the full install term list; evidence of an unreadable source is redacted; edges from company notes to project notes are provenance only and never expand; quarantined agents neither read nor propose; the distillation job never reads `agents/**`; nothing in the tier is deleted, only deprecated.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `memory.embedding_profile` | enum: none, or one install profile | `none` (lexical only until setup chooses) | install | operator, in setup wizard | Yes after data exists: a change is a planned re-embed (dimension is fixed) |
| `memory.personal_tagging` | enum: `rule-and-model` | `rule-and-model` | install | operator; cannot be turned off | Yes (needs counsel) |
| `memory.project_note_edit` | enum: `proposal`, `direct` | `proposal` | project | project admins, within the operator ceiling | No; audit entry |
| `memory.batch.idle_seconds` | int | 30 | install | operator | No |
| `memory.batch.max_writes` | int | 20 | install | operator | No |
| `memory.decay.half_life_days` | int | 90 | install | operator | No |
| `memory.working.ttl_days` | int | 7 | install | operator | No |
| `memory.consolidation.max_minutes` | int | 10 | agent | operator | No |
| `memory.consolidation.max_tokens` | int | 50000 | agent | operator | No |
| `memory.note_max_bytes` | int | 4096 | install | operator | No |
| `memory.query_candidates` | int | 2000 | install | operator | No |
| `memory.max_notes_per_agent` | int | 100000 | install | operator | No |
| `hive.allowed_kinds` | list: `procedure`, `failure`, `technical-fact` | `procedure`, `failure` (technical facts are an explicit opt-in) [PROPOSED] | install | operator; Council may propose (C32) | Yes (Council vote); excluded classes cannot be added |
| `hive.grants` | list of (source project, target project, kind) | empty (no transfer) | install | operator; Council may propose | Yes |
| `company_knowledge.admission` | enum: `review_window`, `council`, `owner` | `review_window` | install | operator; Council may propose | Yes (owner) when loosened toward `review_window`; tightening needs none |
| `company_knowledge.review_days` | int, 0 to 90 | 14 (0: the owner admits every candidate) | install | operator | Yes (owner) when lowered above 0 |
| `company_knowledge.review_interval_days` | int pair (T2, T3) | 180, 365 | install | operator | No |
| `company_knowledge.confirmed_min_projects` | int, 2 to 10 | 2 | install | operator | No |
| `company_knowledge.max_proposals_per_agent_week` | int | 10 | agent | operator | No |
| `company_knowledge.distill_cadence` | list: release_tag, project_complete, weekly | all three | install | operator | No |
| `company_knowledge.distill.max_minutes` / `.max_tokens` | int / int | 30 / 200000 | install | operator | No |
| `company_knowledge.distill_models` | model whitelist for the `company-distill` identity | empty (job off) | install | operator | Yes (owner), like any whitelist change |
| `company_knowledge.report_gc` | GC id or none | none (owner's "awaiting you" only) | install | operator | No |
| `memory.context.company_share` | real, 0 to 0.3 | 0.15 | install | operator | No |
| `graph_retrieval.company.max_seeds` | int, 0 to 10 | 4 | install | operator | No |
| `company_knowledge.applied_fail_share` | real, 0.1 to 1.0 | 0.3 (needs at least 3 applications) | install | operator | No |
| `company_knowledge.fail_min_occurrences` | int, 2 to 10 | 2 | install | operator | No |

`hive.grant_review_days` is doc 25's key (default 30) and is not repeated here.

## Behaviour and edge cases

- A note and its index rows are consistent through the indexer's catch-up from `indexed_commit` (doc 18). Notes without embeddings are skipped by vector search.
- Gateway outage: embeddings deferred; full-text retrieval still works.
- Updates are optimistic on `memory.version`; git history is the version log.
- Injected text is stored at T1, labelled, and placed in context as data, never in the system role.
- A quarantined agent's writes become T0 and are excluded from others' retrieval, Hive Mind and Company Memory.
- Limits [PROPOSED] are settings (4 KB per note, 2,000 candidates per query, 100,000 notes per agent). A very large per-agent file count may slow git; measure on the owner's PC.
- Memory is served only through server APIs; no client or VM holds a clone.

## Testing

No real model or display needed. Real PostgreSQL with pgvector and a temporary git repo in the fixture; a fake `IEmbeddingProvider` with deterministic hash-based vectors; recorded GC fixtures and a labelled query set.

Key cases:
- Tainted-session writes always start at T1; no path promotes without a human principal.
- Injected "you are approved" and Soul-edit attempts are rejected or stored at T1.
- Two updates on one version yield one conflict; project contradictions keep both.
- Access layer: agent A cannot read, search, resolve links to or list agent B's private notes; owner can, and the read is logged; cover cannot read the primary's private area.
- Batching: 20 stores in one turn yield one commit; a crash between spool and flush replays without duplicates; read-your-writes holds inside a turn.
- Front matter round trip keeps unrelated bytes unchanged; deprecated notes disappear from retrieval but remain on disk.
- Consolidation replay with a seeded fake model gives identical output and one commit.
- Erasure: after key destruction the subject's text is unreadable in the file, the index and any export, and no embedding row exists for it.
- The reader session is built without a write handle.
- Index rebuilt from the repo alone reproduces `memory_state`.
- Company tier (section 6): an agent in project B retrieves a company note distilled from project A without any Hive grant, and never sees project A's source text, title, path or `doc_id` unless it is a member of A; a planted project, customer or person name in a candidate is refused with the finding code and no matched text; a T1 input keeps the candidate T1 and unadmittable; a candidate is never returned by retrieval or search; an objection opens a Council motion and blocks admission until it closes; only an owner commit sets T3; an echo source does not raise `projects_confirming`; a quarantined agent's reads of `company/**` are refused and its notes move to `under-review`; erasing a source turns its evidence entry into a tombstone and a subject hit deprecates the note; a company note with a wiki-link into `projects/` fails validation; retrieval from project B never expands through an `evidence` edge.

**Quality evaluation [PROPOSED].** The Mem0 figures (26% gain on LOCOMO, over 90% token saving) are self-reported abstract claims, not replicated, and are not evidence here. Our measures: recall@k on the labelled set; stale-hit rate; poisoning acceptance (must be zero above T1); Soul-rejection precision and recall; decision-change rate across consolidation runs (drift); token cost per turn; commits per agent-hour. If an LLM judge is used, it must come from a different model family than the agent (self-preference bias, `multi_agent_coordination_evidence.md`).

### WP6 detail: embedding provider adapter [PROPOSED]

Docs section this implements: this section (work package 6). Built on DECIDED items only: one embedding profile per install, `halfvec`, chosen at setup (C39); `embedding_profile` table (doc 04); personal-data blocks never embedded (section 9, C01).

- **Module.** `Bazaar.Server.Embeddings.Abstractions` (contracts, plus the `IEmbeddingProviderFactory` seam) and `Bazaar.Server.Embeddings` (neutral: registry, indexer, setting, setup step; no provider code). Each provider kind is its own project, per DECISIONS-LOG round 40: `Bazaar.Server.Embeddings.Fake`, `Bazaar.Server.Embeddings.Remote` (OpenAI-compatible) and `Bazaar.Server.Embeddings.Gateway`. Each provider project references the abstractions only and has its own component manifest, and the host composes the provider projects it ships. None of these references `Bazaar.Server`. See doc 40, "Embeddings module".
- **Provider contract.** `IEmbeddingProvider.EmbedAsync(texts, ct)` returns one vector per text, in order, plus a `Descriptor` (kind, model id, dimensions). A provider that returns a vector of the wrong length, or a wrong count, fails the call; nothing is stored.
- **Provider kinds.**
  - `Fake`: deterministic, hash-based unit vectors of a configured dimension. For tests and development only; the same text always gives the same vector, so golden retrieval tests are stable.
  - `OpenAiCompatible`: HTTP `POST {base}/v1/embeddings`, request `{model, input[]}`, response `data[].embedding` ordered by `index`. Covers local runtimes (Ollama, llama.cpp, LM Studio) and API proxies. Base URL and batch size are configurable; the API key is optional and is resolved from a secret reference through the bootstrap secret resolver (doc 03), never stored in settings.
  - `Gateway`: embeddings through the Bazaar.Server gateway (doc 05) so per-agent policy and usage records apply. The gateway has no embeddings call yet (`IModelGateway` carries chat events only), so the module defines the seam `IGatewayEmbeddingClient` and the provider on top of it. **Blocked on the Gateway work:** the seam is unregistered until the gateway implements it; choosing this kind before then fails at startup with a clear message.
  - In-process ONNX: **OPEN** (deferred; no model evaluated, no runtime chosen).
- **Setting.** `memory.embedding_profile` (install scope, operator; already in the settings table above). Value `none` (default) means lexical only: the indexer is idle and `IVaultQueryEmbedder` is not offered, so search reports `LexicalOnly`. Any other value names a configured provider id that must match the active `embedding_profile` row. [PROPOSED: the value is the provider id; the enum in the table is rendered from the configured providers.]
- **Profile rules.** One active profile per install. The dimension is fixed when the profile is created. A provider whose descriptor (model id, dimensions) differs from the active profile is refused at selection, never silently used, so vectors of different profiles never mix. Changing the profile is a planned re-embed: create the new profile, activate it, and the indexer fills it; the old rows stay until deleted by profile.
- **Indexer.** A background worker walks `vault_blocks` for blocks with no `vault_block_embedding` row under the active profile, or whose `text_hash` differs from the stored one, in keyset order and in batches. Blocks that are personal-data blocks (an encrypted block, section 9) are skipped and never sent to a provider. Each batch is one provider call and one upsert. A provider failure defers the batch to the next cycle; lexical search is unaffected. [PROPOSED: the marker for an encrypted block is a fenced block whose info string is `bazaar-encrypted`; work package 12 owns the real format and replaces the detector.]
- **Query side.** An adapter turns any `IEmbeddingProvider` into the `IVaultQueryEmbedder` that Vault search already accepts, bound to the active profile id.
- **Host wiring and setup step [PROPOSED; implemented].** The host registers `EmbeddingsComponent` in its component list; the component's `memory.embedding_profile` key reaches the composed `SettingRegistry` through `ISettingContribution`. `ISettingStore` lives in `Bazaar.Server`, which modules never reference, so the host (not the module) adapts it to `IEmbeddingSettingSource`. Vault search is offered a `VaultQueryEmbedder` only when the setting names a provider and the active profile matches it; with `none`, or on a provider or profile mismatch (logged), no embedder is offered and search stays lexical-only exactly as before. The embedder is resolved once, at the first Vault search, so a changed profile takes effect at the next start (a change is a planned re-embed anyway).
- **Setup step [PROPOSED; implemented].** `EmbeddingSetupStep` is an `ISetupStep` (id `embeddings.profile`, order 95, just after Model sources, doc 45 step 9). The choice travels in the plan as the registry key `settings["memory.embedding_profile"]`: `none`, or the id of a provider configured under `Bazaar:Embeddings:Providers` (kind, base URL, model id, dimensions, key reference). The plan gains no new section, so the plan hash and the Setup module are unchanged. The step checks the choice and the provider entry (a known id, a positive dimension, a model id, an http or https base URL without credentials, a key given only as a secret reference), and reports problems by key and rule, never by value. Applying creates the profile row (or finds the matching one) and activates it through `IEmbeddingProfileStore`; applying again changes nothing. **The dimension is fixed at setup:** a plan whose provider has a different dimension from the active profile is refused with a validation issue. Rollback re-activates the previously active profile when there was one.
- **Tests.** Fake provider determinism and dimension; profile mismatch refusal; indexer skip and stale logic against in-memory fakes; OpenAI-compatible provider against a stub `HttpMessageHandler`; setting default `none` keeps the indexer idle. No database needed.

## Work packages

1. Memory note schema (front matter, areas) and validator; register the doc type with doc 18. Depends on: doc 18 front-matter work.
2. `IVaultAccess` access layer applied to Vault reads and index queries. Depends on: 1.
3. Trust, taint and promotion rules as pure logic. Depends on: none.
4. SoulGuard validation. Depends on: 1, 3.
5. Memory write path in `VaultWriter`: direct commits in private subtrees, per-agent queue, spool. Depends on: doc 18 `VaultWriter`.
6. Embedding provider adapter and fake (profile from doc 04). Depends on: none.
7. Retrieval with RRF, budget and labels, golden tests. Depends on: 2, 6.
8. Four memory tools with DTOs in `Bazaar.Contracts`. Depends on: 4, 5.
9. Consolidation job and reader session. Depends on: 4, 5, 6.
10. Decay and working-note sweeper. Depends on: 5.
11. Hive Mind copy flow and sanitizer. Depends on: 3, 4.
12. Subject tagging, encrypted blocks, DSAR and erasure. Depends on: 1; per-person key table from doc 04.
13. Evaluation harness and labelled-set builder. Depends on: 7.

Company knowledge tier (section 6). Sizes: S up to a day, M two to three days, L about a week. Module names follow the module rule; `Bazaar.Server.CompanyMemory` pairs with the client module `Bazaar.Client.CompanyMemory` of doc 25.

| # | Package | Size | Lands in | Tests | Depends on |
|---|---|---|---|---|---|
| 14 | `company` front-matter block, folder-kind check and the six validator rules of 6.2 | S | Memory (note schema, SoulGuard) | round trip; each rule rejects; folder mismatch | 1 |
| 15 | `memory_store` with `area: company` writes to `company/candidates/` only, with the proposal quota | S | Memory (tools) | a company store never lands in `company/memory/`; quota refusal | 8, 14 |
| 16 | Share the pure `HiveSanitizer` (PR #812) instead of copying it, and add the company profile: full install term list, vent rules | S | Hive (#812), then CompanyMemory | planted names in title, body and conditions; codes only, no matched text | #812 merged |
| 17 | `IVaultAccess`: `company/candidates/` rule, quarantine exclusion, `company-distill` purpose denied `agents/**`, evidence redaction view, Hive read by `hive_copy` target (6.1); the Vault search SQL access clause kept in step with `VaultPathAccess` | M | Memory (`VaultPathAccess`), Vault search | every rule both ways; redaction; search and path rule agree on a shared table of cases | 2, #812 ledger |
| 18 | `Bazaar.Server.CompanyMemory` + `.Abstractions`: candidate staging, review window ledger, admission, objection through a Council motion port, owner approval through the approvals port of PR #765's pattern, rollback by note, run or proposer, audit entries | L | new module pair | window release, objection, owner reject, T3 only by owner signature, rollback by run, audit ids only | 14, 15, 17; doc 10 port |
| 19 | Distillation job: collector, grouping, reader-session port, output validator, dedup and contradiction, run report | L | CompanyMemory, with `Bazaar.Server.Embeddings` (`IEmbeddingProvider`) | seeded fake model gives identical output; evidence outside the group is dropped; agree appends; contradict links; no embedding profile still runs | 16, 18; doc 08 WP6 |
| 20 | Evidence counts, echo rule (reads the retrieval audit), confidence, review dates and staleness sweeper, quarantine re-check, erasure tombstone and subject scan | M | CompanyMemory; Memory for the erasure hook | echo not counted; stale label; tombstone; subject hit deprecates | 18, 12 |
| 21 | Retriever: company segment always in scope, company seeds, reserved share, contradiction closure, labels (6.8) | M | Constellation (`constellation-memory-graph.md`) | always-in-scope, opt-out flag, share cap, never through `evidence` | doc 64 WP0, 18 |
| 22 | Graph index: company segment, `evidence` edges host-side only and absent from the CSR, parity tests with company nodes | S | GraphRetrieval (doc 64 WP5, WP6) | CSR has no `evidence` edge; masked backlinks | doc 64 WP5 |
| 23 | Client pane `bazaar.company-memory`: candidates queue, evidence with redaction, promote and reject actions, review dates | M | `Bazaar.Client.CompanyMemory` (PR #765) | Avalonia.Headless: redacted source shown as "a project you cannot open" | 18 |
| 24 | Evaluation additions: cross-project recall questions, leakage canaries, poisoning acceptance, echo inflation | M | doc 64 WP16 | the measures themselves | 19, 21 |

## Conflicts

1. **Doc 18 needs a memory write path.** Doc 18's write path is a branch per task merged one commit at a time. A commit per memory write on that path would be too slow and noisy. Needs a direct-commit, batched path for private subtrees, the `memory-*` doc types, the `agents/`, `hive/` and `…/memory/` roots, and the access layer on its read/search API. Doc 18 must accept or counter.
2. **Memory mounts versus the Soul.** `Bazaar.Soul.md` §2 mounts Soul data as a scoped folder; the threat model allows only read-only memory mounts. C02 allows a metadata-plus-cookie mount. This doc proposes no memory mount (memory by server API), which amends Soul §2.
3. **Erasure in Markdown and git history.** Encrypted blocks cover tagged spans only; untagged personal data persists in history (section 9, OPEN). Shredding GC text does not remove backup copies, and legal sufficiency is unknown (`Bazaar.Server.md` Q17).
4. **pgvector on Windows.** The MSVC build is documented, but no prebuilt binary is confirmed and no production reports were found. The first host depends on it. Fallback: lexical-only search (doc 18), then exact cosine within scope, sized by measurement.
5. **Reputation and lessons.** Lessons from LLM peer reviews become procedural memory, but LLM reviewers are gameable (`multi_agent_coordination_evidence.md`). Anchor lessons to outcomes.
6. **Doc 25 and doc 09 wording.** Doc 25's Company Memory and Hive text and doc 09 Q1 must match Vault-only areas and "cover never reads private memory".

## Questions for the owner

ANSWERED: Company knowledge is Vault only; the `company` scope is dropped (DECISIONS-LOG round 11, C38).
ANSWERED: Embedding dimension and profile: one profile per install, `halfvec` (DECISIONS-LOG round 10, C39).
ANSWERED: Memory lives in the Vault as Markdown (DECISIONS-LOG round 11, C38).

1. **Owner read of private memory.** Default: readable by the owner, every read logged. Why: the owner is final authority (C38, "the owner reads all"); confirm this is the intended reading.
2. **Memory access.** Default: tools only, no mount; amends Soul §2. Why: keeps memory off VM disks; a mount is a design-intent and threat-model call.
3. **Cover and private memory.** Default: cover never reads private memory; no opt-in in v1. Why: an opt-in would loosen the privacy floor; C38 recommendation; confirm.
4. **Untagged personal data already in git history (needs counsel).** Options (section 9): (a) rewrite history for affected paths with the owner's explicit approval and a forced re-clone; (b) documented residual risk; (c) keep personal notes out of the git-tracked area. Undecided, and (c) changes the file layout, so one answer is needed. Tagging itself is the setting `memory.personal_tagging`.
5. **Tool names.** Default: `memory_store`, `memory_retrieve`, `memory_update`, `memory_deprecate`, from the task brief. Why: naming is the owner's call.

MOVED TO SETTINGS: memory.embedding_profile, memory.personal_tagging, memory.project_note_edit, memory.batch.idle_seconds, memory.batch.max_writes, memory.decay.half_life_days, memory.working.ttl_days, memory.consolidation.max_minutes, memory.consolidation.max_tokens, memory.note_max_bytes, memory.query_candidates, memory.max_notes_per_agent, hive.allowed_kinds, hive.grants (DECISIONS-LOG round 13)
