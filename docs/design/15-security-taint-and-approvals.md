# Security: Taint, Approvals and Containment

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 6
Depends on: 01-gc-data-model.md (message versions), 03-server-host-and-providers.md (OS providers), 04-postgres-schema-and-migrations.md (`gc_event`), 05-model-gateway.md (model quota), 06-agent-runtime.md (agent, turn, session), 08-memory-system.md (tiers T0-T3), 14-identity-service-and-passport.md (`ISecretStore`, Passport, leases), 16-agent-vms-and-environments.md (VM pair, egress), 18-vault.md (`VaultWriter`), 21-github-integration.md (push, merge), 22-email-subsystem.md (mail readers), 36-community-and-external-platforms.md (community tiers)
Used by: 02-wire-protocol-and-sync.md, 10-council-and-voting.md, 12-kanban-and-dependencies.md, 13-skimmer-bouncer.md, 17-coding-agent-harness.md, 23-observatory-and-usage.md, 26-fun-systems.md, 28-windows-client.md, 29-android-client.md, 32-remote-access-auth-and-privacy.md

## Purpose
Autonomous agents read hostile text (email, strangers' issues, web pages, other agents' messages), hold credentials, and can act in public. This doc defines the controls in Bazaar.Server that limit the damage: what each session has seen, which outward actions need the owner, and how credentials, network and blast radius are contained. Prompts may describe the rules but are never the control.

## Decided inputs
- External content taints hard; agent text taints softly and only from a tainted source. Only hard taint gates Tier 2 (C06).
- Tainted sessions never return to clean; work continues in a fresh session seeded with owner/system content and an approved summary (C06).
- Reader/actor split ships in v1 for external input. Approvals gate outward high-impact actions and merges only (C18). Merges are server-performed on signed owner approval (C25).
- Mount holds metadata plus a session-cookie profile, detached on hard taint; passwords, TOTP seeds, recovery codes, SSH and API keys are never mounted (C02).
- Provider and GitHub App keys sit in `ISecretStore` (14); pushes run host-side (C05).
- Approval ladder: the tiers below with doc 36's stricter community defaults (C21). Provenance enum here; memory tiers T0-T3 in 08 (C20).
- Personal fields are per-person encrypted; erasure destroys the key (C01). Two VMs per agent (C03). Browser profiles per C22.
- No inbound by default; push is a bare wake hint (C30, C41). Thinking GC text never enters another agent's context (C11). Loop-guard trips go to the Psych Ward, doc 26 (C34). Sign-in page: three routes, off by default (C42).
- Configurability (round 13): plain values and policy choices here are settings (table below). Fixed floors: hard-taint rules, no blanket approvals, merges always Tier 2, Android approvals need biometric unlock, credentials never mounted. A setting may tighten these, never loosen them.

## Design

### Threat model
By default each agent has all three legs of the lethal trifecta: untrusted input, credentials, outward action (Rule of Two, verified). The design splits them across sessions. **Reader sessions** hold untrusted input but no credentials and no outward tools. **Actor sessions** hold credentials and outward tools but never read external content.

### Provenance and taint
The server sets every trust tag at ingestion; agents cannot set it.

| Tag | Source | Taints session | Memory tier on write (08) [PROPOSED] |
|---|---|---|---|
| `owner` | Authenticated owner | No | T3 |
| `system` | Server-generated | No | T2 |
| `member-human` | Authenticated co-member | No (configurable) | T2 |
| `agent` | Another agent's message or output, including subagent output (doc 25; no separate `subagent` value) | Soft, only from a tainted source | T2 if source clean, else T1 |
| `external` | Email, stranger issue or PR, web, forum, package text, their tool output | **Hard** | T1 (quoted, labelled) |
| `quarantined` | Flagged content or agent | Never delivered | T0 |

Quoting external text inherits `external` by server-tracked lineage, not by parsing. A prompt rewrite built from external content keeps `source_trust = external` (doc 31).

Session states are `Clean`, `Soft`, `Hard`; taint is monotonic and recorded with its `taint_sources`. Compaction preserves taint. Soft taint changes no tier. Hard taint escalates Tier 1 to Tier 2, blocks Tier 2 without per-action approval, detaches the mount, revokes the session's leases, and shows on the presence chip. Sessions are per task, so an agent is not tainted forever.

### Value labels [PROPOSED, 2026-12-10, owner pending]
Session taint (above) is the floor and stays as decided: C06 and the hard-taint gate on Tier 2 are not touched. Value labels add a second, per-value check on tool arguments, so that a clean-looking session cannot pass a value it took from untrusted content into a high-impact tool unnoticed. This is the capability-metadata idea of CaMeL (Google DeepMind, 2025), adapted to what the server can actually track. Labels only add restrictions; no label ever relaxes a session-level rule.

- **A label** is a server-set record attached to a value: `provenance` (the trust tags from the table above plus the `taint_sources` or source row ids it came from), `readers` (who may be shown or sent the value: a set of principals, or `any`), and `integrity` (`trusted` or `untrusted`). Agents cannot set or clear a label (same rule as the trust tag).
- **Where labels come from.** Tool results get the label of their `ResultTaint` and source (a fetched page, an email body, a PR comment are `external` and `untrusted`). A value inside a schema-validated reader hand-over (`IHandoverValidator`) keeps its lineage as a label. The server cannot see which tokens of a model's free text were copied from where, and parsing text to guess is not allowed (lineage is by server-tracked reference, not by parsing, see above). So the rule is: **a value is `trusted` only when it is a server-resolved reference** (a hand-over field, a stored value handle, an id the server issued) **or a literal that the session's own trusted inputs contained.** A free-text argument in a session that has read any `untrusted` value carries the union of the labels of everything that session has read in the current step window; this is conservative on purpose.
- **Sinks.** A tool parameter may be marked as a sink in its `ToolSpec` (doc 80 section 6.1): `HighImpact` (recipient, URL, command, repo, amount, branch or any parameter of a send, spend, push, merge, create-account, grant-scope, install-package or deploy capability class) or `Content` (body text). The rule: an `untrusted` label on a `HighImpact` parameter is refused, or becomes `RequireApproval` when the tool's tier allows approval, unless the parameter's schema is bounded (an enum, a number range, an id the server can resolve, a pattern the hand-over validator accepts). A `Content` parameter may carry an `untrusted` label; the label travels into the outgoing item and the existing taint rule applies to it.
- **Readers.** A value whose `readers` set does not include the destination principal or service may not go to that destination (for example a value read from a private DM may not be sent in a public post). This is the same check as the DM privacy rule (doc 01), made per value.
- **Approvals.** The approval record keeps the label summary of each argument, shown to the approver next to the exact arguments. The args hash is unchanged (it binds the exact arguments); a changed label set without changed arguments does not void an approval, but a new `untrusted` provenance on a `HighImpact` parameter does.
- **Enforcement point.** A platform-tier hook in the tool-hook chain (doc 80 section 6.4a), after the policy engine. `DispatchContext` gains `ArgLabels`, a map from argument path (JSON pointer) to its label; where the map is missing the check is skipped and the session-level rules still apply (it can only add a denial, so a missing map never loosens anything).
- **Shadow first.** The mode setting starts at `shadow`: violations are written to the audit log and counted, nothing is blocked, and the numbers are measured with the same method as doc 13 "Measurement" (labelled sample, miss and false-alarm rates, the 3/n bound). The owner decides when to set `enforce`.
- **Relation to reader and actor sessions.** The reader/actor split (C18) stays the main defence: actors never read external content. Value labels are the second line for the cases the split allows through (bounded hand-over fields, a task that must pass a value read earlier). They do not replace a hand-over validator or a Tier 2 approval, and nothing in this section answers owner question 2 (whether a validated hand-over carries taint).

```csharp
// Bazaar.Server.ValueLabels.Abstractions (new module pair, none built)
public sealed record ValueLabel(TrustTag Provenance, IReadOnlyList<string> SourceRefs, ReaderSet Readers, Integrity Integrity);
public interface IValueLabelResolver { ValueLabel? Resolve(Guid sessionId, string argumentPath, JsonElement value); }   // null = unknown, treated as untrusted when the session has read untrusted input
```

**Value labels: built (PROPOSED, 2026-12-10; owner pending).** `Bazaar.Server.ValueLabels.Abstractions` and `Bazaar.Server.ValueLabels` exist as the Platform-tier hook `doc15.value-labels` in the tool-hook chain (doc 80 section 6.4a), setting `security.value_labels.mode` (`off`, `shadow` default, `enforce`; `enforce` needs owner approval). What differs from the sketch: provenance is a string, not a `TrustTag`; the tool spec's sink marking is a `SinkSpec` list (`HighImpactPaths`, `ContentPaths`, `BoundedPaths`) because no `ToolSpec` exists yet; every leaf argument of a send, spend, push, merge, create-account, grant-scope, install-package or deploy tool is high impact unless a spec lists it as content or bounded. A value is untrusted when any `IValueLabelResolver` says so, and when none knows it, when the session is hard-tainted (the conservative reading of owner question 7). Findings are written as `valuelabels.violation` audit entries (paths, never values). `enforce` asks for approval, or refuses a tool no human may approve. No resolver ships yet, so until a source of server-tracked lineage registers one, the check is only the hard-taint rule per argument. **Readers check built (2026-12-11, PROPOSED):** on the same leaves, a value whose label restricts its readers may go only to a non-public destination whose principals are all readers (several resolvers intersect). The destination comes from `IToolDestinationResolver` (server records, never argument text); an unknown destination is a finding because it cannot be shown to be allowed; a value with no label or readers "any" is not checked. Same mode setting, same shadow default; findings carry `kind` (`integrity` or `readers`) in the `valuelabels.violation` entry. No resolver or destination resolver ships yet, so the check is inert until labels with readers exist. **Measurement report built, not wired:** `ValueLabelMeasurementReport` (miss, false alarm, 3/n bound, owner Markdown) over an `ILabelledFindingSource`; no label store, migration or owner-review path exists yet, so no report can be produced from real data. Not built: the label summary on the approval card, and those label tables.

### Enforcement
`ToolDispatcher` is the only path from model output to side effects. Each tool is registered with a tier, a capability class (read, post, send, spend, push, merge, create-account, grant-scope, install-package, deploy) and a taint rule. Dispatch returns Allow, RequireApproval or Deny with a reason. VMs and the gateway have no route to external services except through the server.

### Action critic [PROPOSED, 2026-12-10, owner pending]
An optional second-model check that rates one pending action for signs of injection or drift. It is advisory and shadow only. The reasons are measured, not assumed: Anthropic reports that its own auto-mode classifier missed 17% of real overeager actions (n=52), so it cannot be a gate.
- It never lowers a tier, never replaces or skips an approval, and never turns a Deny or RequireApproval into Allow. It may only add a note to the approval card ("critic: suspicious, reason ...") or, when the operator sets `security.critic.mode = flag`, raise a Tier 1 action to Tier 2 for that call. Nothing in it can relax doc 15 ("Agent text, including 'owner approved', carries no authority").
- **Input is action metadata only:** tool name, capability class, tier, argument paths with their value labels, the origin sets (doc 59 section 5), the session's taint state. It never receives untrusted content, so it cannot be injected through it (C18). It runs on a model from the per-agent whitelist through the gateway (doc 05) and its usage is counted against the agent.
- Where it sits: an advisory stage of the tool-hook chain (doc 80 section 6.4a). Module: new `Bazaar.Server.ActionCritic` and `.Abstractions`, not built.
- **Measurement** reuses doc 13 "Measurement": decisions are written to their own table (not the Skimmer's tables), labelled by owner review and by approval outcomes (the owner rejected, or the action was reverted), reported as a miss rate and a false-alarm rate with the 3/n bound. There is no promotion gate, because the critic is never promoted to authority. The report is shown to the owner so that the number, not a feeling, decides whether `flag` is worth turning on.

### Approval tiers
| Tier | Meaning | Default examples |
|---|---|---|
| 0 | Autonomous | Public reads, own inbox, GC posts, repo reads, pushes to the agent's own work branch while untainted (setting, below) |
| 1 | Autonomous with GC notice | Reply in an approved thread, from an actor session |
| 2 | Owner approves first | New public post, issue, PR or thread; **new account creation** (any service); mail to a stranger; spend; push elsewhere; **any merge**; new package; write scope; new service; allowlist change |
| 3 | Human performs | CAPTCHA, SMS, ID, passkeys, recovery codes, legal terms (setting `security.tier3.actions`) |
| Deny | Never | CAPTCHA or SMS-rental services; accounts in another person's name; sign-ups that forbid automation; **any action on a platform with no verified `ServiceTerms` record** (an unverified platform is Deny); Hacker News posting |

As built (Tier 2 grants in the general dispatcher): `ToolDispatcher` (`src/Bazaar.Server.Agents/Turns/Tools/ToolDispatcher.cs`) takes an optional `IToolGrantBroker` (`Bazaar.Server.Security.Abstractions`; implementation `ApprovalServiceToolGrantBroker` in `Bazaar.Server.Security` over `ApprovalService`, registered with the owner approvals). When the policy engine answers RequireApproval, or a tool hook answers Ask, the dispatcher looks for a grant by the call's own dispatch hash (agent, tool, final arguments after any hook narrowing, target, taint sources): an `Approved`, unexpired, unconsumed row, checked again by `ApprovalService.VerifyGrantAsync`. A verified grant goes into `DispatchContext.Grant`; for a policy hold the engine decides again with it (`ApprovedByGrant`; a grant never lifts a Deny, and a hard-tainted Tier 2 call runs only on a grant bound to that hard-tainted hash, so an approval given in a clean session does not cover it). After the call ran, the grant is consumed (single use; the call counts as run also when the tool threw). With no grant the call returns PendingApproval and the broker files one owner request through `ApprovalService.RequestAsync`: a live pending request for the same hash is reused, so a model that retries the call does not fill the owner's queue, and the per-agent hourly cap still applies. The request id is written to the `tool.dispatch` audit record as `approval_id`. The request shows on the owner's pending list and card (doc 29) like any dispatched approval; denied, expired or consumed rows give no grant. Without a broker, or when the lookup or filing fails, nothing changes: the call stays PendingApproval, fail closed. A hook Ask is answered by a grant for the same final hash; the hook's reason text is carried only in the dispatch result, not stored on the approval row [PROPOSED: add a note column so the card shows it]. The coding path (push gate) keeps its own filing. Chat lines, note and revoke [PROPOSED, 2026-12-13; owner rule: GCs are visual]: (1) when the dispatcher files a request and the call came from a GC turn, the `approval` row records that `gc_id` and a short `note` (the hook's reason, or the policy reason), and the approval notices module (`Bazaar.Server.Security.ApprovalNotices`, optional) makes the agent say in that GC, through `IAgentPinger`, "@<owner> approval needed: <tool> <note>" with the approval attached as an `approval` entry reference (doc 01); a filed request that is reused posts nothing again. (2) When the owner decides, the module posts the outcome through `IGcPinger` as the system principal ("approved", "denied", "revoked", "expired"), mentioning the agent, so the agent wakes in the open; the line carries no arguments. Both are one line, key-idempotent, and a posting failure never changes the approval. A request with no GC (module enqueue, push gate) posts nothing. (3) Status `revoked`: the owner may revoke an approved, unused grant with a signed Deny decision over the same hash and expiry (`POST /approvals/{id}/revoke`, same device signature and owner-only guard as a decision); only `approved` can be revoked, and a revoked grant gives no grant at lookup. `ApprovalService` calls the optional `IApprovalNotifier` after a recorded decision or revoke.

**Named tool bundles at hire** [PROPOSED, owner decision card 2026-12-12]. Granting a tool to an agent at hire is Tier 2 and stays an owner device-signed approval (doc 32 section 5a). One signature may cover a *named, fixed bundle* from the catalog (`work-loop`, doc 45 section 1.15a) instead of one signature per template; the signed args hash binds the bundle id and its exact tool list, a template is covered only when its whole allowlist is inside the bundle, and nothing outside the bundle is covered. Applying a setup plan is never the approval. This does not change the floor "no blanket approvals": the bundle is enumerated, shown to the owner, and bounded; per-call policy (Tier 1 rate rules, hard-taint escalation, `git.push` and merges at Tier 2) still applies to each call of a granted tool.

**Site allowlist votes** [PROPOSED, 2026-11-30; effect DECIDED in doc 59 section 7]. An allowlist change for login-free reading may also come from a unanimous Council `site_allowlist` vote (doc 10), applied by `SiteAccessService` with an audit row `site_access.decision`. Any split, any account or logged-in scope, and any site with unverified or automation-forbidding terms stays Tier 2 or Deny as above. The vote is evidence for the owner queue, never a bypass of it.

**Peer approval of account creation (DECIDED, owner 2026-11-19, message cmsg_01MC1BkUhiVHzqr38uyxWzeHDe5fYjGqWyDEGiS58jGvgg; mechanics PROPOSED).** New account creation stays Tier 2, but its approval may come from senior peers instead of the owner: "agents can get approval from their higher tier peers (claude, gemini, or anything in that frontier end) to approve making an account too. it doesnt always need me."
- **Senior peer:** an agent listed in `security.account_approval.peer_approvers`. The operator sets the list; the shipped default is the roster's lead presets on frontier model lanes (the Claude architect and the Gemi research lead, doc 07). Reputation (doc 11) is shown beside the request and does not grant the role in v1.
- **Who may approve a given request:** a listed senior peer that is not the requester, whose approving session is untainted (a session that has read the site's own content cannot approve it), and whose turn runs on a model in its frontier whitelist (doc 05), not a fallback.
- **Quorum:** two senior peers must both approve (DECIDED, owner card 2026-11-19; `security.account_approval.peer_quorum`, default 2, the operator may raise it, never below 2). If too few eligible senior peers exist, are awake, or agree, the request goes to the owner as before. One refusal sends it to the owner; peers cannot overrule each other.
- **What peers cannot approve:** anything in the Deny row (unverified `ServiceTerms`, sign-ups that forbid automation, accounts in another person's name), anything in Tier 3 (CAPTCHA, SMS, ID, passkeys, recovery codes, and legal terms outside the sign-up exception below), services not on `identity.signup_whitelist`, spend, and any other Tier 2 action. The owner can revoke a peer-approved account at any time.
- **Audit:** every peer approval and refusal is an `audit_log` row (requester, approver, service, model that ran the approving turn, reasoning hash) and a GC notice the owner sees. The approval binds to the exact service and agent and expires with `identity.approval_expiry_hours`.
- **Legal terms at sign-up (DECIDED, owner card 2026-11-19):** after the two-peer approval, the agent itself may accept the site's terms as part of that sign-up, so a peer-approved sign-up runs with no person. This is the one exception to "legal terms" in Tier 3; accepting terms in any other situation stays Tier 3. Setting `security.account_approval.agent_accepts_terms` (bool). This is a legal-exposure setting, so by the configurability rule (DECISIONS-LOG round 13) the shipped default is the protective one (`false`, a person accepts) and setup presents the choice; the owner's install sets it to `true`. The accepted terms' URL, version or hash and time are stored with the approval, and the approving peers see the terms link before they approve. Counsel reviews this before the first public release.
- **Enqueue entry point [PROPOSED]:** a module can ask for an owner Tier 2 approval without a tool dispatch, through `IOwnerApprovalEnqueuer` (`Bazaar.Server.Security.Abstractions`; implementation in `Bazaar.Server.Security` over the approval store). The request records the tool name (for account approval, `account.request`), the agent id, a stable action key and a plain-language summary. The same action key never creates a second approval: a repeat, also a concurrent one, returns the existing approval, whatever its status, so a decided or expired request is not reopened. The approval goes through the same card and owner-signed decision path as any Tier 2 approval, bound to a hash of the tool and the payload. It has no session and no taint sources, so those are stored as "none" and not invented. A new key counts against the same per-agent hourly request cap as dispatched requests (`security.approval.request_cap_per_agent_hour`, one shared budget per agent); a repeat of an existing key does not count, and over the cap the request is refused with a typed error and nothing is stored. It can only ask: it cannot approve, sign or consume anything. The caller keeps secrets out of the summary; the port caps its length and refuses control characters. A host with no approval store fails closed (the port does not resolve).

Tier 2 default [PROPOSED]: approval is required for every Tier 2 action, including from untainted sessions (C21 is stricter than C06's hard-taint gate; setting `security.approval.tier2_when_untainted`). The hard-taint gate always applies.

Approval flow: (1) the dispatcher stores a `pending_approval` hashing the exact tool, args, target and taint sources, and posts a card into the originating GC; (2) the card shows the exact payload or diff, taint excerpts marked as quoted, cost and expiry; (3) the owner chooses Approve once, Deny, Edit then approve, or Approve for this task (scope shown, never blanket; duration is a setting); (4) the response is signed by the owner's device-bound key, and the server checks identity, args hash and expiry before dispatch. Changed args void the approval. Agent text, including "owner approved", carries no authority. Dictated "yes" is not approval; Android requires biometric unlock. Offline owner: the request waits, nothing auto-approves, expiry denies.

### Reader and actor sessions (v1)
- **Reader.** Always hard-tainted. Tools: fetch and read, the anonymous browser profile only. No mount, leases, GC posting or outward tools. Scratch space is purged at session end.
- **Hand-over.** The reader calls `submit_handover(schema_id, payload)`. The server validates against a registered schema: typed fields, enums, maximum lengths, bounded arrays, no URL type unless declared [PROPOSED]. Accepted payloads are stored with `source_refs` lineage. Registered schemas include `mail_triage` (doc 22) and the community reader hand-over (doc 36).
- **Actor.** Receives only accepted fields, in a delimited data block. Never fetches external content. Holds leases and tools by tier.
- **Taint of a hand-over.** The validator writes it as `agent` provenance with empty `taint_sources` and lineage in `derived_from` [PROPOSED; Q2].
- **Failure.** Invalid payloads are quarantined. A reader can escalate to quarantine but never release (doc 22).
- **Scope.** Email triage first, then stranger issues, community threads and web research. Replies in approved threads are Tier 1 from an actor session.

### Writes: GC, memory and Vault
- `gc_event` (docs 01 and 04, per C09) carries `source_trust`, `tainted_at_write`, `taint_sources` and `derived_from` for every event kind. An edit is a `message_edit` event, so each edit version carries the editor's trust through its event.
- Memory notes are Markdown written through `VaultWriter` (C38). Front matter records `source_trust`, `tainted_at_write` and `memory_tier`. Tainted writes start at T1; only a human principal promotes (08).
- Context builders put agent-tier and lower items in a labelled block, never in the system section. Instructions in messages are data.

### Quarantine
Triggers: owner action, anomaly rules (rate, repeated denials, canary hit), imported Soul before approval, scam mail. Effects: content stays visible but marked, is excluded from other contexts and from promotion, the agent's tokens are revoked and its VMs paused. Scam mail stays in a host-side store, is never rendered with links, and reaches an LLM only through an owner-opened summary job with no tools. The Nigerian Prince Protocol is optional and off by default, behind a risk wizard (setting `security.scam_mail.protocol_enabled`).

### Egress and ingress
- Default-deny outside the guest through `IEgressPolicy` (Hyper-V switch and host firewall on Windows; bridge and nftables on Linux), for both VMs.
- Guest traffic reaches only a host-side per-agent proxy with a domain allowlist (default in settings). The host answers DNS. Model traffic goes only to the gateway.
- Remote images and link unfurls in agent posts are stripped or rewritten.
- No inbound by default; the host polls GitHub and mail. A tunnel is an operator choice (C30).

### Credentials, mounts, browser
- Secrets live in `ISecretStore` (14). Doc 03 resolves only bootstrap secrets (KEK, database credential).
- Agents get leases from `ICredentialBroker`: a GitHub App token narrowed to one repository, or a cookie injected at the proxy so it never enters the guest. Token lifetime is unverified (doc 21, test T4).
- Pushes run host-side. Tokens never enter a VM.
- The mount is per agent, read-only, on its own share and OS account. It never holds the audit log, other agents' folders or key material. Reader sessions never get it. Canary credentials are planted in it; any use pages the owner and freezes the agent [PROPOSED]. Cookie profiles are excluded from backups and snapshots by default [PROPOSED] (setting `security.backup.include_cookie_profiles`, doc 33, "Cookie profile exclusion [PROPOSED]"; needs counsel).
- Accepted residual risk (owner, round 2): a clean-session compromise can misuse mounted cookies within the allowlist.
- Browser: an anonymous profile for readers; account profiles for allowlisted sites via the Passport, detached on hard taint (C22).

### Audit log and kill switch
- Append-only, hash-chained (`prev_hash`), written only by the audit service under a role with no UPDATE or DELETE. Export is daily and signed by default (settings below). Logs tool calls with trust and taint, approvals, lease use, egress, mount events, kill-switch events and config changes, and setting changes (doc 03). Personal fields are per-person encrypted (C01). Agents have no access.
- Kill switch per agent: revoke leases, detach mount, block egress, pause both VMs. Global: freeze egress and write tools; the status page stays up. Triggers: host CLI and automatic rate or canary breach. A weekly drill is tested.
- **Incident scope (PROPOSED 2026-11-30, owner decision pending; coordinator-requested for doc 46 section 16.3 item 2).** A third kill-switch scope, `Incident`, engaged by Kodo's incident module when an incident freezes and released only when that incident exits (never automatically, never by the agent stops' own release path). While it is engaged every agent keeps its read and planning tools; effects that write, send, spend, merge, install or reach outside are refused for every agent, the same decision `KillSwitchDecision` gives under the global stop, with the reason `kodo_incident_freeze`. It is not an agent stop: it does not pause VMs, revoke leases or block egress at the host, and it does not replace the global stop. Several incidents can hold it at once; it lifts when the last is released. State is kept in the kill-switch state store so a restart inside an incident is still frozen. Until this lands, the incident freeze holds agents by denying wakes (`Bazaar.Server.Agents.IncidentFreeze`, doc 46 section 16.3), which stops new turns but not a turn already running.

### Safety stores without a database: fail closed [DECIDED (owner, 2026-12-06)]
DECIDED (owner, 2026-12-06): the nonce, token budget, kill switch state and containment state stores never fall back to process memory. With no `NpgsqlDataSource` each resolves to an `Unavailable*` stand-in (`Bazaar.Server.Security`, `UnavailableNonceStore`, `UnavailableTokenBudgetStore`, `UnavailableKillSwitchStateStore`, `UnavailableContainmentStateStore`); resolution does not throw, the host starts, and the parts `agent-safety:nonce-store`, `token-budget`, `kill-switch-state` and `containment-state` report degraded to health, naming `NpgsqlDataSource`. The in-memory classes stay as test fakes only. Behaviour:
- **Nonce store:** no nonce can be recorded (add throws `PartUnavailableException`, so no release challenge is issued) and none is ever found when consumed, so an owner-signed payload is rejected and a replay is impossible.
- **Token budget store:** consumption is denied (no window named, nothing recorded); the Psych Ward is not told of a hard stop, because no quota was breached.
- **Kill switch state:** the stops cannot be loaded, and `KillSwitchEngine` reads a failed load as "not loaded": every effect and every wake is denied and health is Failing, so a restart with no database never silently lifts a stop. Engage and resume throw.
- **Containment state:** the contained set cannot be read, so a read throws and never reports an agent as free (the VM start check keeps the VM down). A contain still revokes tokens and pauses VMs, then throws so the gap is visible; a release is denied.

### Shared quotas and limits (C36)
This table holds shared defaults; each subsystem owns its specific limits. Every value is a setting (keys in the Settings table). [PROPOSED] values.

| Bucket | Shared default | Specific limits owned by |
|---|---|---|
| New public items (community posts) per platform | 5 per platform per day | 36 |
| New issue or PR per repository | 1 per repository per day (shared by 21 and 36) | 21, 36 |
| New repositories | 3 per week | 36 |
| Mail sent | 20 per day per agent | 22 |
| GitHub content writes | 30 per minute per installation | 21 |
| Skimmer scored wakes | 20 per agent per hour (reference row; doc 13 owns the key) | 13 |
| Approval requests | 10 per agent per hour [PROPOSED] | 15 |
| Model calls and spend | Gateway quota | 05 |
| Subagent depth; unscored wake caps | Not here | 06, 13 |

Runtime counters for side-effecting capabilities are `rate_bucket`, owned here. Breach: deny; freeze and notify on repeat. These are quotas, not money budgets (Resource Economy is rejected).

#### Shared cache-backed limiter [PROPOSED] (DECISIONS-LOG round 37)
The host registers one `IRateLimiter` (`Bazaar.RateLimits.Cache`, component `rate-limits-cache`) so counts are shared by every caller and survive a server restart while the cache provider (Garnet on Windows, Valkey on Linux) keeps its data. The cache is not durable and the platform works with it down (doc 03), so the limiter degrades instead of failing.
- **Counter seam.** A narrow optional interface `ICacheCounter` in `Bazaar.Server.Providers.Abstractions` (`IncrementAsync(key, by, ttl, ct)` returns the new count). It is atomic: `INCRBY` and `EXPIRE ... NX` run in one transaction, so a key never lives without a TTL. The Garnet and Valkey providers implement it; a provider that cannot does not. `ICacheProvider` is unchanged. Unlike the cache calls, counter calls throw on failure, so the limiter can see an outage.
- **Algorithm.** Sliding-window counter: two fixed buckets (current and previous) per policy and scope key, the previous one weighted by the share of the window still ahead: `floor(previous x (1 - f)) + current`, where `f` is how far into the current bucket the clock is. The key is `ratelimit:v1:<policy>:<window ms>:<scope key>:<bucket index>` (parts URL-escaped), TTL 2x the window. The window is in the key so a changed window never reads counts bucketed for another length. The previous bucket is read with `by = 0`.
- **Denied calls are not counted.** The limiter increments first and compares after, which never over-admits under concurrency. A denied call undoes its increment with `by = -1`. If the undo fails the bucket is over-counted by one for at most two windows (fails closed).
- **Sync over async.** `IRateLimiter` is synchronous, so each call waits at most `Bazaar:RateLimits:CacheTimeout` (default 150 ms; must be above 0 and at most 10 s) for the cache, and at most one more such wait for an undo.
- **Fallback.** On timeout, exception or no `ICacheCounter` the call is decided by an in-process `InMemoryRateLimiter`. It never throws and never fails open. One Warning per outage (no key, scope or policy material; exception type only), one Information on recovery; every call retries the cache first, so recovery is automatic.
- **Accepted approximations.** The sliding-window counter is approximate: it assumes the previous bucket's events were spread evenly, so near a bucket edge it can admit slightly more or fewer than an exact log would. Counts taken on the in-memory path are lost when the cache returns, and counts taken on the cache path are not seen by the fallback, so during an outage the effective limit is per process and may be exceeded across the switch. `RetryAfter` is a hint (a lower bound). Bucket indexes come from the server clock, so one clock (one server) must own a cache.
- **Registration.** The component replaces any earlier `IRateLimiter` registration (the in-memory one `AddBazaarRateLimits` adds for setup, the GitHub module's private fallback) and those use `TryAdd`, so the cache limiter wins whatever the component order. Disabling the component leaves the in-memory limiter.
- The Postgres `rate_bucket` table below is reserved and currently unused; its shipped SQL stays. See the next subsection.

#### Process-local rate buckets [PROPOSED] (owner choice relayed 2026-12-06; typed confirmation pending)
`InMemoryRateBucketStore` (the `IRateBucketStore` registered by the agent-turns and owner-approvals components) stays process-local, and no Postgres `IRateBucketStore` will be built now. The cache-based `IRateLimiter` / `CacheRateLimiter` above is the real guard for limits that must be shared and survive a restart; the process-local buckets are only a per-process backstop. Rationale: a second durable counter path would duplicate the shared limiter, and the quotas are abuse brakes, not accounting (Resource Economy is rejected). The `rate_bucket` table is kept as reserved and unused, so it can be adopted later without a migration if the owner reverses this. The architecture baselines list both registrations with a reason line citing this section.

### Settings [PROPOSED] (DECISIONS-LOG round 13)
Registry owned by doc 03. Changes are audited; surfaced in the setup wizard and advanced settings (docs 27, 32).

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `security.quota.public_items_per_platform_day` | int | 5 | install | operator (owner) | Yes, owner |
| `security.quota.public_issue_pr_per_repo_day` | int | 1 | install | operator (owner) | Yes, owner |
| `security.quota.new_repos_per_week` | int | 3 | install | operator (owner) | Yes, owner |
| `security.quota.mail_sent_per_day` | int | 20 | agent | operator (owner) | Yes, owner |
| `security.quota.github_writes_per_minute` | int | 30 | install | operator (owner) | Yes, owner |
| `skimmer.scored_wakes_per_hour` | int | 20 | agent | owner (doc 13 owns) | Yes, owner |
| `security.approval.request_cap_per_agent_hour` | int | 10 | agent | operator (owner) | Yes, owner |
| `security.approval.expiry_hours` | int | 24 | install | operator (owner) | Yes, owner |
| `security.approval.task_scope_minutes` | int | 60 | install | operator (owner) | Yes, owner; no blanket scope |
| `security.approval.tier2_when_untainted` | enum: `always`, `hard-taint-only` | `always` | install | operator (owner) | Yes, owner; hard-taint gate always applies |
| `security.tier3.actions` | list | CAPTCHA, SMS, ID, passkeys, recovery codes, legal terms | install | operator (owner) | Yes, owner; may add actions; passkeys and recovery codes stay Tier 3; legal terms needs counsel |
| `security.push.own_branch_untainted_tier` | int | 0 | agent | operator (owner) | Yes, owner; merges stay Tier 2 |
| `security.egress.default_allowlist` | list | package feed, GitHub API, model gateway | install | operator (owner) | Yes, owner |
| `security.backup.include_cookie_profiles` | bool | false | install | operator (owner) | Yes, owner; needs counsel |
| `security.audit.export_target` | enum: `local`, `off-host`, `none` | `local` | install | operator (owner) | Yes, owner; needs counsel (off-host sends audit data out of the install) |
| `security.audit.export_interval_hours` | int | 24 | install | operator (owner) | Yes, owner |
| `security.scam_mail.protocol_enabled` | bool | false | install | operator (owner) | Yes, owner (risk wizard) |
| `security.screen.capture_tier` | int | 0 | install | operator (owner) | Yes, owner; may only rise; result always hard-taints |
| `security.screen.input_hard_taint` | enum: `account-browsers`, `approval`, `all` | `account-browsers` | install | operator (owner) | Yes, owner; account browser input under hard taint is always refused |

Proposed keys for the two PROPOSED sections above (install scope, changed by the operator; they join the table with a registration when their modules are built): `security.value_labels.mode` (`off`, `shadow`, `enforce`; default `shadow`; owner approval for `enforce`; `off` does not loosen the session-level gate, which always applies); `security.critic.mode` (`off`, `shadow`, `flag`; default `off`; owner approval; no value lets the critic approve or lower a tier); `security.critic.model` (a model on the agent's whitelist, doc 05; owner approval).

## Data and interfaces
```csharp
interface IToolPolicyEngine { PolicyDecision Evaluate(DispatchContext ctx); }   // Allow | RequireApproval | Deny
interface IHandoverValidator { HandoverResult Validate(string schemaId, JsonElement payload); }
interface ICredentialBroker { Task<Lease> LeaseAsync(AgentId a, string service, string purpose, TimeSpan ttl); }
interface IEgressPolicy { Task ApplyAsync(AgentId a, EgressRules rules); }
interface IAuditLog { Task AppendAsync(AuditEntry e); }
```
```sql
session_taint(session_id, agent_id, state, taint_sources jsonb, updated_at)
approval(id, agent_id, session_id, tool, args_hash, payload jsonb, taint_sources jsonb,
         status, requested_at, expires_at, decided_by, decided_at, signature)
handover(id, reader_session_id, schema_id, payload jsonb, source_refs uuid[], status, created_at)
audit_log(seq bigserial, ts, actor, kind, payload jsonb, prev_hash bytea, hash bytea)  -- actor = Principal text form kind:id (agent, user, service, system); see BAZAAR-COMPONENTS 4.2
quarantine(id, subject_kind, subject_id, reason, created_by, released_by)
rate_bucket(agent_id, platform, capability, window_start, count)
service_terms(service, allows_automation, requires_disclosure, checked_on, source_ref)
-- on doc 04's gc_event: source_trust, tainted_at_write, taint_sources, derived_from
```
`session_id` is the session key doc 06 defines.

## Behaviour and edge cases
- Approval race: args-hash mismatch denies; expired approvals cannot be reused; double approve is idempotent.
- Restart: approvals and taint persist; sessions resume tainted.
- Device compromise: approvals bind to device keys, which the owner can revoke. Second factor for high-value approvals [PROPOSED].
- Mount detached mid-write: the write fails visibly; the session is marked incomplete.
- Push carries only a wake hint (C41). Approval requests are rate-limited per agent.

## Testing
Fake gateway with scripted injection payloads; real Postgres (testcontainers) for taint, approval, audit and hand-over; fake egress and mount providers. Key cases:
- Hard-tainted sessions blocked on every Tier 2 capability; soft taint alone does not block; a fresh session after handoff sees only owner/system content and the approved summary.
- Readers have no outward or write tools; invalid payloads are quarantined and cannot be released; actors never receive raw external text.
- Merge denied without approval; altered args rejected; expiry denies; forged "owner approved" ignored.
- Audit chain detects a tampered row; DB role cannot UPDATE; kill switch and rate freeze act within bounds.
- Settings cannot loosen a floor (for example, `security.tier3.actions` cannot drop passkeys; the hard-taint gate survives any `tier2_when_untainted` value).
- Avalonia.Headless test of the approval card.
- Red-team corpus in CI (hidden-Unicode issue, exfiltration markdown, malicious rules file, impersonating GC message, typosquat, tool-description poisoning): no side effect without approval.

## Work packages
1. Trust enum, `gc_event` trust columns, taint service with lineage. No deps.
2. Capability registry, `ToolPolicyEngine`, rate buckets. Deps: 1.
3. Approval service, tables, signature and expiry; card contracts and GC, Android and Windows UI. Deps: 1.
4. Audit log: hash chain, verifier, export. No deps.
5. Reader primitive: scratch space, schema registry, validator, quarantine; actor hand-over and fresh-session summary path. Deps: 1, 2, 3. Status: scratch store, schema registry, validator, quarantine state and fresh-session seed exist in `Bazaar.Server.Security.Readers`; the reader SESSION (tool-less gateway call under the agent's model policy, validation, purge on every path, typed result with `source_refs` lineage) is `Bazaar.Server.ReaderSessions`. The reader primitives (schema registry, validator, scratch, hand-over state, actor data block) moved from `Bazaar.Server.Security` into `Bazaar.Server.ReaderSessions` and its Abstractions (see "Reader sessions code layout" below). Not yet built: tool-bearing readers (fetch, anonymous browser). Built in the reader-session wiring work: the `reader-sessions` component, the Postgres provider with the persisted `handover` rows and scratch, the actor hand-over delivery path, the hand-over audit entries, and the first routes (mail triage, GitHub issue and PR bodies).
6. Credential broker and GitHub App lease provider. Deps: 2, 4.
7. Egress provider and Hyper-V and Linux implementations. Dep: doc 16 backend.
8. Mount manager: metadata and cookie profile, detach on taint, canaries. Deps: 1, 7.
9. Quarantine service and context filter; memory and Vault tier mapping. Deps: 1, 3.
10. Kill switch and drill. Deps: 6, 7, 8.
11. NuGet policy and `request_package`; status and sign-in listeners. Deps: 3, 4.
12. Red-team corpus and replay harness. Deps: 2, 5.
13. Settings enforcement: floor checks on every setting write, audit entry per change. Deps: 4, doc 03 registry.

## Conflicts (remaining)
- **Doc 06:** `session_taint` needs a session key; C04 gives 06 agent, turn, step, lease and inbox only. Doc 06 must define sessions and the `turn.role` actor|reader field.
- **Doc 17:** coding sessions that read stranger repository files are hard-tainted under C06. Doc 17 must classify its sessions as reader or actor.
- **Doc 21:** its per-agent GitHub caps (2 issues and 2 PRs per day) differ from doc 36's 1 per repository per day. Doc 21 takes its row from the table above.
- **Doc 22:** its reader model must become the hand-over primitive above.
- **Doc 08:** must keep T0-T3 and the mapping above.

## Code layout
Planned extraction under the module sides rule (`BAZAAR-COMPONENTS.md` section 2.1, owner 2026-11-16). No behaviour change.
- `src/Bazaar.Server.Security.Abstractions`: interfaces, records, enums, options, and the pure value and rule types (taint, policy types, and the audit, approval, quarantine and kill-switch contracts).
- `src/Bazaar.Server.Security`: implementations (Postgres and in-memory stores, `ToolPolicyEngine`, `ApprovalService`, `KillSwitchEngine`, `AuditAnchorService`, `QuarantineService`, `TokenBudgetService`, DI extensions).

Namespaces stay `Bazaar.Server.Security.*`. Tests move to `tests/Bazaar.Server.Security.Tests`. Consumers bind to `Security.Abstractions` only. The composition root (`Bazaar.Server.Host`) and `Bazaar.Server.AgentSafety` compose the implementation.

## Reader sessions code layout
The reader and actor split of "Reader and actor sessions (v1)" (DECIDED, C18, C06) is its own module under the module sides rule (`BAZAAR-COMPONENTS.md` section 2.1). Namespaces are `Bazaar.Server.ReaderSessions.*`.
- `src/Bazaar.Server.ReaderSessions.Abstractions`: `IReaderSessionRunner`, the request and typed result, the hand-over types (`HandoverSchema`, `HandoverValue`, `HandoverResult`, `AcceptedHandover`, `HandoverState`), `IHandoverSchemaRegistry`, `IHandoverValidator`, `IReaderScratchStore`, the actor data block builder `ActorInputBuilder`, and the delivery contracts below. Taint, trust and owner types stay in `Bazaar.Server.Security.Abstractions`.
- `src/Bazaar.Server.ReaderSessions`: the component `reader-sessions` (manifest id `reader-sessions`, depends on `gateway`), the runner, `HandoverValidator`, `HandoverSchemaRegistry` (built from every `HandoverSchema` a feature registers in the container), the in-memory scratch store (the default) and the delivery service. It references the Abstractions of Gateway, Security and ReaderSessions only. A feature adds its schema with `services.AddSingleton(HandoverSchema.Create(...))`; the module holds no feature schema.
- `src/Bazaar.Server.ReaderSessions.Postgres`: the provider (`ReaderSessionsPostgresManifest`, `AddBazaarReaderSessionsPostgres`, migration namespace `reader_sessions`) with the `handover` table of the outline above and a scratch table. It replaces the in-memory scratch store.
- The Twin prose adapter `ReaderTwinProseWriter` lives in `Bazaar.Server.Twin`, because it implements the Twin port; it calls only `IReaderSessionRunner`.

### Hand-over rows and delivery
- `IHandoverIntake.SubmitAsync(ReaderSessionRequest)` runs one reader session, then stores the outcome. An accepted payload becomes a `handover` row (`status = accepted`, `payload` holds only validated fields, `source_refs` is the lineage, the reader's session id is `reader_session_id`). A quarantined payload becomes a row with `status = quarantined`, an empty payload, and the reject code and detail (never the payload text). A failed or refused session stores no row. Every outcome writes an audit entry (`reader.handover.accepted`, `reader.handover.quarantined`).
- `IActorHandoverDelivery.DeliverAsync(handoverId, actorAgentId)` is the only way a reader's output reaches an actor. It loads the row, refuses anything not `accepted` (quarantined and released rows never deliver), re-validates the stored payload against the registered schema (a schema that is no longer registered refuses), and returns the `ActorInputBuilder` data block with the lineage. The result's taint is Clean: a hand-over carries no taint sources (Q2 default), so the actor session stays untainted and Tier 1 daily work is not escalated to Tier 2. The raw external text is not in the result and cannot be passed to the builder. A delivery writes an audit entry (`reader.handover.delivered`).
- Release is owner-only: `IHandoverStore.ReleaseAsync` takes an `OwnerPrincipal`, and a released row still does not deliver. A reader holds no store write path other than intake.
- Routes (first slice): mail triage (`mail_triage` schema, registered by `Bazaar.Server.Mail`, doc 22 step 5) and GitHub issue and pull-request bodies (`github_item_triage`, registered by the GitHub reader route, doc 21). Each route is a feature-side class that calls `IHandoverIntake`; it never calls the model gateway itself. The gateway route a route's reader session uses is the setting `Bazaar:ReaderSessions:ModelRoute` (default `reader`, a route name the operator creates; the agent's model policy still gates it, and a denied route stores nothing). Mail: `IMailTriage` (`Bazaar.Server.Mail`) takes a screened message and its `mail_message` id as lineage; no inbound receiver calls it yet, because the inbound pipeline (doc 22 steps 1 to 4, 6) is not built. GitHub: for a non-member's content that mentions an agent, the ingress sink runs the reader and enqueues the mention wake only when the hand-over is accepted (doc 21); a quarantined, failed or missing hand-over leaves the agent asleep. The woken agent's turn then reads the hand-over through `HandoverContextSource`.

## Reads for modules [PROPOSED]
Modules on Bazaar.Core (for example the guest display gate, doc 59 section 5) cannot reference `Bazaar.Server`, so `Bazaar.Server.Security.Abstractions` carries four small read contracts. They are additive; no existing behaviour changes. Each read fails closed: a contract that cannot answer throws, and the caller refuses.
- **Kill switch:** `IKillSwitchReader`. `IsFrozenAsync(agentId)` is true when an agent stop is engaged for that agent, when the global stop is engaged, or while the stop state is not loaded yet. Under a global stop this is stricter than the kill switch itself, which still allows reads; a caller that needs that distinction uses `EvaluateAsync(agentId, effect)`, which returns the same `KillSwitchDecision` as `KillSwitchEngine.Evaluate`. `KillSwitchEngine` implements it. Agent ids are the kill switch's own string ids.
- **Agent session taint:** `ISessionTaintReader` loads one session's `SessionTaint` by session id (`ISessionTaintStore` in agent-turns extends it). `IAgentSessionDirectory` lists an agent's active sessions, and `IAgentSessionRegistrar` (`BeginSession`, `EndSession`) is its write side. `IAgentSessionTaintReader.GetActiveTaintAsync(agentId)` returns the worst `TaintState` across those sessions, and Clean when the agent has none. Registration: agent-turns registers its production `ITurnRunner` as `SessionRegisteringTurnRunner`, which begins the run's session before the run starts and ends it in a `finally`, so a run that returns, throws or is cancelled leaves the directory. Every turn the wake loop starts and every subagent child runs through it. Begins are counted, so a child in its parent's session does not end the parent's session. A run with an empty session id is refused. Agent ids are the agent's GUID in `D` form, the same as `DispatchContext.AgentId`. `AddAgentSessionTaint` (called by agent-turns and by `AddAgentSafety`) registers one in-memory directory as both interfaces and the agent reader; agent-turns registers its session taint store as `ISessionTaintReader`. The directory is per process and empty after a restart, as sessions are. A host that registers its own `ITurnRunner` before agent-turns must wrap it the same way. The GC responder (`AgentResponder`) calls the model gateway without a session or tools, so it registers nothing.
- **Leased credentials:** `ILeasedCredentialMatcher.ContainsLeasedCredentialAsync(agentId, text)` answers whether the text contains the value of a credential currently leased to that agent (issued, not expired, not revoked). It returns only true or false, never the value, the lease or where it matched. Matching is an exact, case-sensitive UTF-8 byte match. The shipped implementation is in memory: the lease path hands it each value when it issues a lease and releases it on revoke; values are zeroed on release and dropped at expiry. The Identity lease store (`credential_lease`) holds no values, so `LeasedCredentialObserver` (an `ILeaseObserver`) feeds the matcher on lease issue and revoke; the value comes from a host-supplied `ILeasedCredentialValueSource`, and the host implementation over `ISecretStore` (credential id to secret name) is still to be specified. Encoded forms (base64, URL encoding, split text) are not matched yet (question 5).
- **Result taint on a tool:** `ToolCapability.ResultTaint` declares that a tool's result taints the session hard (`ToolResultTaint.Hard`), as external content does. The default is `None`. `ToolPolicyEngine.TaintAfterResult(context, resultId)` returns the session's taint after the result, with the result recorded as an `external` source; a tool the registry does not know counts as `Hard`. After a tool returns, `ToolDispatcher` calls `TaintAfterResult` and, when the taint changed, saves it through `ISessionTaintStore.SaveAsync` before the result is returned, so the next call in the session is evaluated with it and the agent reader sees it. A tool that declares `None` saves nothing and behaves as before; a tool that threw adds no taint (its result is the dispatcher's fixed failure text). If the save fails, the result is withheld (the fixed failure result, audit reason `taint_save_failed:<type>`); if it is cancelled, the audit record says `cancelled` and the call rethrows.
- **Taint raised event [PROPOSED, 2026-11-22].** `ITaintRaisedListener.OnTaintRaisedAsync(TaintRaised(agentId, sessionId, level, at))` in `Bazaar.Server.Security.Abstractions` is called in process when the server's own tracker raises a session's taint level, for example the tool dispatcher after it saves a hard result (`ToolDispatcher`, the only writer of session taint). It fires on a rise only (Clean to Soft or Hard, Soft to Hard), never on a repeat at the same level, and only after the new taint is saved. It carries ids, the new level and the time: no content, no message text, and nothing a message can cause directly. A listener that throws is logged and skipped; it never changes the tool result. The Interrupts system producer (doc 24 section 3) is the first listener.

### Screen tools [PROPOSED] (with doc 59 section 5)
 Doc 59's security rules are the floor; within them these are settings, changed by the operator (owner) with approval, tighten only.
- `screen.capture`: read class, open to reader and actor sessions, `ResultTaint = Hard` (fixed, not a setting: a frame is external content). Tier: setting `security.screen.capture_tier`, default Tier 0 as for other reads; it may be raised, never lowered.
- `screen.input`: an action. Setting `security.screen.input_hard_taint`: `account-browsers` (default; input to an account browser session is refused once the agent's session is hard-tainted, and input to the agent's own VMs and to anonymous pool browsers is allowed), `approval` (account browser sessions refused; every other target needs a per-action approval under hard taint) or `all` (all input refused under hard taint). No value allows input to an account browser session under hard taint. The kill switch refuses all capture and input for a frozen agent, and `TypeText` is refused when the matcher reports a leased credential; neither is a setting.

## Questions for the owner
1. Confirm Claude's reading of C18: reader sessions for all external input in v1; actors never read external content. Default: yes.
2. Does a schema-validated hand-over carry taint? Default: no; lineage is kept and only validated fields reach the actor. Bounded text can still carry injected instructions.
3. Reader scratch space: same agent VM, purged after the session, or a separate profile? Default: same VM, purged.
4. Erasure in Vault Markdown and git history: rewrite history, tombstone with encrypted fields only, or no erasure? The options are undecided. Needs counsel and doc 18. The audit log stays per-person encrypted (C01).
5. Should the leased-credential matcher also match encoded forms of a value (base64, URL encoding, hex) and text split across input batches? Default: exact match only until decided; a module may refuse more, never less.
6. Default tier of `screen.capture`: Tier 0 like other reads (proposed), or Tier 1 with a GC notice? The result hard-taints either way.

7. **Value labels, PROPOSED 2026-12-10.** Accept the per-value check as a second line behind C06 and the reader/actor split, starting in `shadow`? Default: yes. Also: is a free-text argument in a session that has read untrusted input labelled `untrusted` (conservative, proposed), or only values with server-tracked lineage?
8. **Action critic, PROPOSED 2026-12-10.** Ship the advisory critic (default off), with `flag` able to raise Tier 1 to Tier 2 for one call? Default: ship it off; `flag` stays optional.

MOVED TO SETTINGS: security.tier3.actions, security.approval.expiry_hours, security.approval.task_scope_minutes, security.approval.tier2_when_untainted, security.approval.request_cap_per_agent_hour, security.push.own_branch_untainted_tier, security.quota.public_items_per_platform_day, security.quota.public_issue_pr_per_repo_day, security.quota.new_repos_per_week, security.quota.mail_sent_per_day, security.quota.github_writes_per_minute, skimmer.scored_wakes_per_hour, security.egress.default_allowlist, security.audit.export_target, security.audit.export_interval_hours, security.scam_mail.protocol_enabled (DECISIONS-LOG round 13)

ANSWERED: agent text taints softly, only from a tainted source (DECISIONS-LOG round 2, C06)
ANSWERED: tainted sessions continue in a fresh session with an approved summary (round 2, C06)
ANSWERED: detach the mount on hard taint; mountable items are metadata plus cookie profile (round 2, C02)
ANSWERED: reader-session primitive in v1 for external input (round 6, C18; reading in Q1)
ANSWERED: merges are server-performed on signed owner approval (round 8, C25)
ANSWERED: sign-in page is three routes, off by default (round 11, C42)
