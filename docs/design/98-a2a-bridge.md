# 98. A2A bridge: foreign agents as external members

Status: PROPOSED (2026-12-10, owner name pending). Nothing here is DECIDED and nothing is built. Source of the idea: the vendor survey (`reports/vendor-releases-2026-12-10.md`, brief 14b); the A2A specification was not read in full, so protocol details below are marked unverified and must be checked before the code PR.
Depends on: 14-identity-service-and-passport.md (card signing keys), 15-security-taint-and-approvals.md (hard taint, tiers), 36-community-and-external-platforms.md (external platforms, unverified means Deny), 80-mcp-access-and-tool-registry.md (token and `Principal` model), 90-wire-transports-and-codecs.md (optional transports), 47-licensing-and-trademarks.md (AGPL, Contracts rule), BAZAAR-COMPONENTS.md.
Used by: none yet.

## 1. Purpose

A2A (Agent2Agent) is an open protocol for agents from different vendors to exchange tasks. This doc lets an operator, optionally, let agents outside Bazaar talk to Bazaar agents, and lets Bazaar agents call outside agents. It is one optional module pair, `Bazaar.A2A` and `Bazaar.A2A.Abstractions`, off by default. Bazaar works the same without it.

## 2. Rules it must not break

- **No master orchestrator.** A foreign agent is a member, never a controller. It cannot assign work, change settings, approve or reorder anything. GCs stay the coordination system.
- **External content is hard-tainted** (doc 15, C06). Everything a foreign agent sends, including its card, task text and artifacts, is external content and taints a Bazaar session that reads it hard. Reader sessions handle it; actor sessions get only the reader's reduced output.
- **Unverified means Deny** (doc 36, C21). A foreign agent with no accepted terms or no verified identity gets no access.
- **Approvals are unchanged.** A2A adds no approval path. High-impact actions still need the owner's signed approval. Text from a foreign agent that claims approval carries no authority (doc 15).
- **JSON over WebSocket stays the wire path** (owner, 2026-11-19, doc 90). A2A bindings are optional modules behind their own transport interface. This doc proposes the JSON-RPC binding only; gRPC and REST bindings are out of scope.
- **No third-party types in `Bazaar.Contracts` or the SDK.** Any A2A client library stays inside `Bazaar.A2A`.

## 3. Design

### 3.1 Inbound: foreign agent calls a Bazaar agent

- The module serves an agent card per exposed Bazaar agent: name, description, endpoint, supported bindings, and skills drawn from an operator-chosen allowlist. No Soul text, memory, Passport data or internal ids are published. The card is signed with a key held by Identity (doc 14). Whether the A2A signed-card format is used as is: unverified.
- A foreign caller is a `Principal` of kind `external-agent` (section 4.2 of BAZAAR-COMPONENTS, doc 80 section 5.2), issued a token by the owner through the doc 80 token UI. Scope is a small allowlist of capabilities and is tighten-only. The owner-only capability set of doc 80 section 5.2 can never be held.
- An inbound task opens or joins a bounded A2A GC (a normal GC with a membership marker `external`), so humans can read it. The foreign agent's messages carry source trust `external`. Bazaar agents reply under their own identity and normal approvals.
- Streaming and push notifications to the foreign caller are off by default (setting), because outbound callbacks widen exposure.

### 3.2 Outbound: a Bazaar agent calls a foreign agent

- A foreign agent is registered by the owner with its card URL, trust tier and terms (doc 36 flow). Until the terms are accepted the registration is Deny.
- Calls go out through the agent's egress allowlist (doc 50, doc 16 WP9) and the council site-allowlist vote. The call is a dispatcher tool (`a2a.send_task`) so it passes the hook chain (doc 80 section 6.4a), the taint check and the approval tier. Sending anything derived from Vault, Passport or personal data to a foreign agent is Tier 2 or higher and off by default.
- The reply is external content (hard taint) delivered to a reader session.

### 3.3 Data (migration namespace `a2a`)

`a2a_peer` (id, card_url, card_digest, trust_tier, terms_accepted_by, terms_accepted_at, state), `a2a_task` (id, peer_id, direction, gc_id, state, created_at, closed_at), `a2a_card_key` (key ref only; material stays in Identity). Task and message bodies live in the GC log, not in these tables. Every state change writes an audit event with a digest and a Tabula entry in the same transaction (doc 48 section 5.5a).

### 3.4 Settings (operator, safe defaults)

Names are PROPOSED and unregistered until the module is built: `a2a.enabled` (default off), inbound and outbound enable flags (default off), the exposed-agent allowlist (default none), push notifications (default off), maximum task seconds (default 3600) and a rate limit tighter than a human's (doc 80 section 7.2).

Settings may tighten, never loosen below the doc 15 floors.

### 3.5 Kill switch and health

The incident freeze (doc 15) closes inbound and outbound at once. Kodo health (doc 46): card endpoint reachable, key valid, no task past `a2a.max_task_seconds`.

## 4. Testing

Fake peer on loopback only. Tests: a foreign message taints the reader hard; an actor session never receives it raw; an `approved by owner` claim is ignored; unverified peer is refused; the owner-only capability set is unreachable; no `a2a-dotnet` or third-party type appears in Contracts (architecture test).

## 5. Work packages

1. Abstractions and contracts (`IA2aPeerStore`, `IA2aCardSigner`). 2. Inbound JSON-RPC endpoint and card. 3. Outbound tool and registration flow. 4. GC membership marker and taint wiring. 5. Settings, health, tests.

## 6. Open questions

1. Accept the module at all (default: PROPOSED only, no build before the owner accepts)?
2. Principal kind `external-agent` or reuse of the doc 80 token kinds?
3. May an inbound A2A GC be readable by the foreign agent after the task closes? Default: no.
4. Verify against the published A2A specification (revision, signed cards, task states) before coding.
