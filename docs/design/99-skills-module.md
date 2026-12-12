# 99. Skills: digest-bound Agent Skills in their own module

Status: PROPOSED (2026-12-10, owner name pending; section 3.7 and the Open Questions answers added 2026-12-12, still PROPOSED). Nothing is built. Owner direction, 2026-12-09 (relayed by the coordinator): skills are their own module, `Bazaar.Skills` plus `Bazaar.Skills.Abstractions`, not folded into the Soul bundle code. Source of the idea: vendor survey brief 12c (`reports/vendor-releases-2026-12-10.md`).
Depends on: 07-soul-system.md (bundle format, `skills/<name>/SKILL.md`), 54-soul-marketplace.md (bundle verification and quarantine), 15-security-taint-and-approvals.md (taint, approvals), 18-vault.md (source of truth), 80-mcp-access-and-tool-registry.md (tool dispatch).
Used by: 06 (agent context), 07.

## 1. Purpose

A skill is a folder with a `SKILL.md` (instructions, optional files). Doc 07 already lists skills as part of a Soul and ships them inside bundles. What is missing is a first-class, reviewable unit that agents can load on demand, that is bound to a content digest, and that is approved before it takes effect. This doc adds that as a separate optional module.

## 2. Rules it must not break

- **Tool dispatch is the only path from model output to side effects** (doc 15, DECIDED). A skill is text and helper files for the model. It grants no tool, no capability and no approval. Scripts in a skill are never executed by the skills module.
- **Skill text from outside is external content** (hard taint, C06) unless owner-authored. An agent-authored skill is soft-tainted agent text.
- **No second approval path.** Activating a skill uses the owner's signed approval (doc 15, doc 32 section 5a), like a Soul bundle import (doc 07).
- **Vault is the source of truth** (doc 18): skill files live as Markdown in the Vault git repo; Postgres indexes digests and approval state only.
- **Modules are optional.** Souls and bundles work without `Bazaar.Skills`; when absent, bundle skill folders are kept in quarantine as inert files.

## 3. Design

### 3.1 Unit and digest

A skill is `skills/<name>/` with `SKILL.md` and optional referenced files. Its digest is SHA-256 over a canonical listing of `path:sha256` (the doc 07 manifest rule), with a size ceiling per skill and per file (settings). Any change produces a new digest and a new version row, and the approval does not carry over.

### 3.2 States

`quarantined` (imported or newly written, no effect) -> `reviewed` (owner has seen the diff against the previous digest) -> `approved` (owner-signed, bound to the digest) -> `revoked`. Only `approved` skills can be loaded. A digest mismatch at load time fails closed and raises a health warning.

### 3.3 Loading

An agent sees a short index (name, one-line description) of the skills it is allowed to load, as an `IContextSource` on the existing assembler (doc 06). The body of `SKILL.md` is loaded only when the agent calls the `skills.load` tool, which returns the text labelled with its taint and digest. Per-agent allowlists come from the Soul's skill refs (doc 07). Context cost is counted like any other source.

### 3.4 Import and export

Import reuses doc 54 verification (per-file digests, signature, secret-pattern scan, human review) and lands in `quarantined`. Export is unchanged from doc 07. Marketplace moderation stays in doc 54.

### 3.5 Data (migration namespace `skills`)

`skill` (id, name, owner_scope), `skill_version` (skill_id, digest, size, source_trust, state, approved_by, approved_signature_ref), `skill_grant` (agent_id, skill_id), `skill_audit` (name, digest, action, actor, at: registers, reviews, approvals, revocations, supersessions, grants, loads and refused loads, each naming the digest). An approval writes its audit row in the same transaction as the state change. Unique index: at most one approved version per skill. A Tabula chain entry is added in that transaction once a Tabula port exists; until then the missing chain entry is a named gap. With no database the module degrades (owner, 2026-12-06: no in-memory fallback): nothing is granted or approved, so no agent sees or loads a skill.

### 3.6 Settings

`skills.enabled` (default true when installed), `skills.max_skill_bytes` (default 262144), `skills.max_file_bytes` (default 65536), `skills.max_files` (default 64), `skills.index_max_entries` (default 50), `skills.allow_agent_authored` (default false: agent-authored skills stay quarantined until reviewed). Ceilings are placeholders to be measured later (Open Question 2), settings and operator-tunable. Settings may tighten, never loosen below doc 15 floors. Only keys the module builds are registered; the keys above are the whole set.

### 3.7 Owner approval, grants and GC visibility (PROPOSED)

- **Approval flow.** Only the owner moves a version to `approved`. The owner's device signs an owner payload (doc 32 section 5a) for action `skills.approve` whose args hash is SHA-256 of `skill:<name>` , a newline and the version digest. `IOwnerSignatureVerifier` is the only check, as for the Talent tool grants (doc 25, `talent.tool_grant`); a bearer token alone approves nothing, and there is no second approval path. The `reviewed` step is a plain owner action (the owner has seen the diff against the previous digest) and needs no signature. `revoke` is owner-only and needs no signature (it only removes effect).
- **Audit.** An approval or revocation writes one audit entry (skill name, digest, approver) in the same transaction as the state change. Hash chains live only in Tabula (doc 40); if no Tabula port is wired the module records the digest and the audit entry only and reports the missing chain entry as a gap, never fabricating one.
- **Grants are off by default.** `skill_grant` rows are the only way a skill becomes visible to an agent. No grant row means the skill is not in the agent's index and `skills.load` answers "not found" for it. A grant for a skill that is not `approved` shows nothing. Granting is an owner action; the Soul's skill refs (doc 07) stay owned by the Soul module and are only read as grant suggestions (Open Question 1).
- **Taint.** A version's `source_trust` is `owner` (owner-authored), `external` (imported or fetched; hard taint, C06) or `agent` (soft taint). `skills.load` labels every result with the taint and the digest, so the session taint rules of doc 15 apply to the loaded text. An agent-authored version stays `quarantined` unless `skills.allow_agent_authored` is true, and even then needs the owner's review and signature.
- **Fail closed.** At load the module recomputes the digest of the Vault files and compares it with the approved digest. A mismatch refuses the load, marks the module health as warning, and logs the mismatch. It never serves the changed text.
- **GC visibility rule (owner, 2026-12-12).** GCs are visual and agents chat like real developers. The module adds no hidden agent-to-agent channel and no background push of skills. An agent shares a skill with a teammate by posting a GC message that names it (`skills/<name>`, digest) or attaches it; the teammate still needs their own grant to load it. The module never copies, shares or grants a skill on an agent's behalf. A grant made by the owner is an owner action, visible in the audit trail and the owner's UI.
- **Routes (owner only).** `GET /skills` (list with state and digest, no skill text), `POST /skills/{name}/register` (reads `skills/<name>/` from the Vault and records its digest in quarantine; the owner names the source trust, default `external`), `POST /skills/{name}/versions/{digest}/review`, `POST /skills/{name}/versions/{digest}/approve` (signed payload), `POST /skills/{name}/versions/{digest}/revoke`, `PUT`/`DELETE /skills/{name}/grants/{agentId}`. Names are validated as Vault path segments.

## 4. Testing

Digest change revokes approval; a tampered file fails load; quarantined skill cannot be loaded; skill text from an imported bundle is hard-tainted; no script runs; `skills.load` goes through the hook chain and logs the digest.

## 5. Work packages

1. Abstractions and digest library. 2. Store and migrations. 3. Quarantine and approval flow. 4. Context source and `skills.load` tool. 5. Import bridge to doc 54. 6. Tests.

## 6. Open questions

Answered with the stated defaults (PROPOSED, owner name pending):

1. **Soul skill refs.** `Bazaar.Skills` only reads them (as grant suggestions); the Soul module owns them. Grants are separate rows and off by default.
2. **Size ceilings.** The defaults in 3.6 are placeholders; they are settings, and measuring real skills sets the shipped numbers. This stays OPEN until measured.
3. **Plugins and tool bundles.** Not here; a separate doc later.

Still OPEN, not built in the first slices: the review view with the diff against the previous digest (the text and the diff come from the Vault git history in the owner's client; no route serves skill text), result taint raised on the session by source trust (`skills.load` labels the text with its taint and digest, and its policy entry carries no result taint, because that is per tool and not per call), the import bridge to doc 54 (built only if its verification code is reusable without a second copy; otherwise imported bundle skills stay inert quarantine files as 2 says), Tabula audit chain entry (gap until a Tabula port exists), a client UI for review and approval.
