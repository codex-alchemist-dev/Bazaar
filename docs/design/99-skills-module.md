# 99. Skills: digest-bound Agent Skills in their own module

Status: PROPOSED (2026-12-10, owner name pending). Nothing is built. Owner direction, 2026-12-09 (relayed by the coordinator): skills are their own module, `Bazaar.Skills` plus `Bazaar.Skills.Abstractions`, not folded into the Soul bundle code. Source of the idea: vendor survey brief 12c (`reports/vendor-releases-2026-12-10.md`).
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

`skill` (id, name, owner_scope), `skill_version` (skill_id, digest, size, source_trust, state, approved_by, approved_signature_ref), `skill_grant` (agent_id, skill_id). An approval writes an audit entry with the digest and a Tabula entry in the same transaction.

### 3.6 Settings

`skills.enabled` (default true when installed), `skills.max_skill_bytes`, `skills.max_file_bytes`, `skills.allow_agent_authored` (default false: agent-authored skills stay quarantined until reviewed). Settings may tighten, never loosen below doc 15 floors.

## 4. Testing

Digest change revokes approval; a tampered file fails load; quarantined skill cannot be loaded; skill text from an imported bundle is hard-tainted; no script runs; `skills.load` goes through the hook chain and logs the digest.

## 5. Work packages

1. Abstractions and digest library. 2. Store and migrations. 3. Quarantine and approval flow. 4. Context source and `skills.load` tool. 5. Import bridge to doc 54. 6. Tests.

## 6. Open questions

1. Should `Bazaar.Skills` also own the Soul's skill refs, or only read them? Default: only read.
2. Size ceilings (default values to be measured).
3. Do plugins (tool bundles) belong here later? Default: no, separate doc.
