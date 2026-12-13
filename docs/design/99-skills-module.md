# 99. Skills: digest-bound Agent Skills in their own module

Status: PROPOSED (2026-12-10, owner name pending; section 3.7 and the Open Questions answers added 2026-12-12, still PROPOSED). `Bazaar.Skills`, `Bazaar.Skills.Abstractions` and `Bazaar.Skills.Http` are built, and `Bazaar.Skills.SkillsComponent` is listed in distribution.json. Owner direction, 2026-12-09 (relayed by the coordinator): skills are their own module, `Bazaar.Skills` plus `Bazaar.Skills.Abstractions`, not folded into the Soul bundle code. Source of the idea: vendor survey brief 12c (`reports/vendor-releases-2026-12-10.md`).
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
- **Routes (owner only).** `GET /skills` (list with state and digest, no skill text), `GET /skills/folders` (skill folder names in the Vault, so the client can offer unregistered folders; no text) [PROPOSED, 2026-12-13], `GET /skills/{name}/versions/{digest}/files` (the files of that version for the owner's review view, see 3.8) [PROPOSED, 2026-12-13], `GET /skills/agents/{agentId}/grants` (skill names granted to one agent) [PROPOSED, 2026-12-13], `POST /skills/{name}/register` (reads `skills/<name>/` from the Vault and records its digest in quarantine; the owner names the source trust, default `external`), `POST /skills/{name}/versions/{digest}/review`, `POST /skills/{name}/versions/{digest}/approve` (signed payload), `POST /skills/{name}/versions/{digest}/revoke`, `PUT`/`DELETE /skills/{name}/grants/{agentId}`. Names are validated as Vault path segments.

### 3.8 Owner client: the Skills pane [PROPOSED, 2026-12-13; owner name pending]

The owner reviews, approves, grants and revokes skills from the Bazaar clients, never from a web page (CLAUDE.md: no web client). Found missing while building it: the routes of 3.7 gave the client no way to see a skill's text, which folders exist, or who holds a grant, so three owner-only read routes are added above.

- **Modules.** `Bazaar.Client.Skills` (the `ISkillsPort` and its HTTP client, the approval gate, the view model) and `Bazaar.Client.Skills.Avalonia` (the pane). Pane kind `bazaar.skills`, palette command `nav.skills` (mnemonic `skills`), no Ctrl chords. Both are optional client modules listed in the Linux and Windows heads' `distribution.json`. Nothing in `Bazaar.Client.Core`.
- **List.** Versions from `GET /skills`, grouped by state in the doc 3.2 order: quarantined, reviewed, approved, revoked, each with name, short digest, source trust (shown as its taint: owner, external = hard taint, agent = soft taint), size and description. Vault folders from `GET /skills/folders` that have no version yet show as "not registered" with a Register button and a source picker (default external, as the route).
- **View.** Selecting a version fetches `GET /skills/{name}/versions/{digest}/files`. The server reads `skills/<name>/` from the Vault, applies the 3.6 ceilings and recomputes the digest; it answers 200 `{ digest, source, files: [{ path, sizeBytes, sha256, text }] }` only when the Vault files hash to the requested digest, and 409 `text_changed` otherwise (a superseded version, or files edited since registration). `text` is null for a file that is not valid UTF-8. The client recomputes the digest from the returned files with the same `SkillDigest` rule and shows the text only when it matches, so what the owner reads is exactly what the signature will bind. The text is shown as inert, read-only text with its taint label; nothing in it is rendered as a link, run or sent to a model. Reading writes no audit row and changes no state. The diff against the previous digest stays OPEN (the earlier text lives only in Vault git history).
- **Actions by state.** Quarantined: Mark reviewed (`.../review`; disabled for agent-authored text while `skills.allow_agent_authored` is false, and a 403 `agent_authored_not_allowed` is shown in words). Reviewed: Approve. Any state but revoked: Revoke (owner-only, unsigned, as 3.7). Approve is offered only after the text has been viewed in this pane with a matching digest.
- **Approval.** Approve runs the device-side gate, built like the Talent tool grant gate (doc 25, `ToolGrantGate`): only the card's own button counts, a fresh biometric, then the device approval key signs an owner payload (doc 32 section 5a) for action `skills.approve` with args hash SHA-256 of `skill:<name>`, a newline and the digest, a five-minute lifetime and a fresh nonce, sent to `.../approve`. A signed approval is never replayed from this device. The gate uses the same presence check and enrolled approval key as the merge button and the tool-grant card (`Bazaar.Client.DeviceApproval`, Windows Hello on Windows, the TPM key and confirm dialog on Linux). With no signing gate on the device (no enrolled approval key, or no signed-in owner) the button is not offered and the pane says the approval must be signed on a device that can. A 403 from the server means the signature was refused; nothing is retried.
- **Grants.** For an approved skill the pane lists the agents from the org snapshot (`IOrgSnapshotSource`, doc 24), each with a Grant or Remove toggle that sends `PUT` or `DELETE /skills/{name}/grants/{agentId}`; the current state comes from `GET /skills/agents/{agentId}/grants`. A grant on a skill that is not approved shows nothing to the agent (3.7), so the pane offers grants only on approved skills. Granting posts nothing to any GC and contacts no agent (GC visibility rule above); the owner tells an agent in a GC like any developer would.
- **Errors.** 403 `forbidden` shows "Only the owner can manage skills"; 503 shows that the server has no skills store; 409 `wrong_state` reloads the list. A 404 without a Skills error body means the optional `skills-http` component is off (it is off by default), and the pane says the operator must turn it on. The client cannot read `skills.allow_agent_authored`, so Mark reviewed stays offered for agent-authored text and the server's 403 `agent_authored_not_allowed` is shown in words. Each click sends one request; a click while a request is in flight is ignored.
- **Found while driving it against a real host [PROPOSED, 2026-12-13].** The host's method gate (`UseBazaarGetOnly`, which answers 405 to any write it does not list) did not list `/skills`, so every register, review, approve, revoke and grant answered 405 on a real host; it now lets `/skills` take GET, HEAD, POST, PUT and DELETE (no PATCH). The register route read its body only when a `Content-Length` was sent, so a JSON body sent chunked was ignored and every skill registered as `external`; it now reads the body itself, and an empty body still means the default.
- **Layout.** Wide: the list on the left, the selected version on the right. Below 820 pixels (the pane beside the chat): one column, the detail below the list, scrolled into view on selection.
- **Proof.** Headless Avalonia drives the pane against a real host with a real passkey sign-in: register, view, review, approve with a software device approval key enrolled for the owner, grant, revoke.

## 4. Testing

Digest change revokes approval; a tampered file fails load; quarantined skill cannot be loaded; skill text from an imported bundle is hard-tainted; no script runs; `skills.load` goes through the hook chain and logs the digest.

## 5. Work packages

1. Abstractions and digest library. 2. Store and migrations. 3. Quarantine and approval flow. 4. Context source and `skills.load` tool. 5. Import bridge to doc 54. 6. Tests.

## 6. Open questions

Answered with the stated defaults (PROPOSED, owner name pending):

1. **Soul skill refs.** `Bazaar.Skills` only reads them (as grant suggestions); the Soul module owns them. Grants are separate rows and off by default.
2. **Size ceilings.** The defaults in 3.6 are placeholders; they are settings, and measuring real skills sets the shipped numbers. This stays OPEN until measured.
3. **Plugins and tool bundles.** Not here; a separate doc later.

Still OPEN, not built in the first slices: the review view with the diff against the previous digest (the client shows the current text through the 3.8 files route, which serves only text that hashes to the requested digest; the earlier text for a diff lives only in Vault git history), result taint raised on the session by source trust (`skills.load` labels the text with its taint and digest, and its policy entry carries no result taint, because that is per tool and not per call), the import bridge to doc 54 (built only if its verification code is reusable without a second copy; otherwise imported bundle skills stay inert quarantine files as 2 says), Tabula audit chain entry (gap until a Tabula port exists). The client UI for review and approval is section 3.8 (PROPOSED).
