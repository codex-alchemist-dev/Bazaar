# 100. External integration surfaces: API, MCP, SDK, CLI, webhooks and the rest

Status: PROPOSED (2026-12-10, owner name pending). Nothing here is DECIDED. This is a map and a build order, not a new spec: where a surface already has a doc, that doc owns the detail. Three gaps get a first design here (sections 5.1 to 5.3). Modules and plugins (the way Bazaar itself is extended) are out of scope.
Depends on: 02-wire-protocol-and-sync.md, 15-security-taint-and-approvals.md, 80-mcp-access-and-tool-registry.md, 90-wire-transports-and-codecs.md, 95-bazaar-sdk.md, 97-workload-authorization-grant.md, 98-a2a-bridge.md, 99-skills-module.md.
Used by: none yet.

## 1. Purpose

The owner asked (2026-12-10) whether Bazaar has the integration surfaces developers expect (API, MCP, SDK and the usual tooling around them), what the design is, and how to design what is missing. This doc records the state as read from docs and `main` on 2026-12-10, and proposes the order to close the gaps.

## 2. Rules every surface must keep

- **Every feature is its own module** (`Bazaar.<Module>` plus `.Abstractions`). Nothing here goes into `Bazaar.Server` or `Bazaar.Client.Core`.
- **JSON over WebSocket stays the floor** (doc 02, DECIDED). Other transports and codecs are optional modules (doc 90).
- **No web client** (CLAUDE.md). A docs portal or API explorer is a static read-only artifact, not a client.
- **One enforcement point.** Every outside entry (MCP, CLI, HTTP, A2A, webhooks in) goes through server-side checks once: token, scope, rate limit, audit against a `Principal` (doc 80 section 5.1). No front end enforces on its own.
- **Outside content is hard-tainted** and outside callers never hold approval capability, `admin.*` or the owner's authority (doc 15, doc 48).
- **Off by default, operator-configured, safe default, audited.** Settings may tighten, never loosen below the floor (configurability rule). Proposed keys are listed as prose until the module registers them.
- **No third-party types in `Bazaar.Contracts` or `Bazaar.Sdk`** (doc 47, doc 98).

## 3. State of each surface (2026-12-10)

| Surface | Doc | Doc status | Built on main |
|---|---|---|---|
| Realtime wire (JSON/WebSocket, gRPC, QUIC, WebTransport, codecs) | 02, 90 | DECIDED floor, rest PROPOSED | Yes: `Bazaar.Server.Transport.*`, `Bazaar.Server.Wire.Codecs`, client transports |
| Published schema and discovery (`schema.lock.json`, JSON Schema, CDDL, golden frames, `/.well-known/bazaar/wire`) | 90 sections 5, 6 | PROPOSED | Yes (`Bazaar.Server.Wire.Discovery`), except `wire.proto` |
| HTTP routes (settings, blobs, GC history, dashboard, status, approvals and others) | 02 "Authenticated HTTP surface" | PROPOSED | Yes: many `Bazaar.*.Http` modules behind `Bazaar.Server.Http.Auth`. No machine-readable description |
| .NET SDK | 95 | PROPOSED | Yes, thin: `Bazaar.Sdk` (WebSocket only; no HTTP client, reconnect or replay; README still says net10) |
| MCP server for outside agents | 80 section 5 | PROPOSED | **No** (`McpAccess`, `ToolRegistry` absent; only `ToolHooks`) |
| Headless CLI (`bazaar-agent`) | 80 section 5.4 | PROPOSED | **No** |
| Tokens for outside callers | 80 section 5.2, 5.6 | PROPOSED | **No** |
| MCP client (Bazaar agents use outside MCP servers) | none general; doc 20 (Studio bridge), doc 91 section 7 (loopback tool bridge) | n/a | Those two special cases only |
| A2A | 98 | PROPOSED | No |
| Agent Skills | 99 | PROPOSED | No |
| Workload identity for calls out (WAG) | 97 | PROPOSED | Partly (`Bazaar.Server.CredentialBroker.Wag*`) |
| Webhooks in | 21 | PROPOSED | Yes (GitHub: `Bazaar.Server.GitHub`) |
| Webhooks or event stream out | none | n/a | Audit sinks only (syslog, stream, signed file, replica: `Bazaar.Server.AuditSinks`) |
| OpenTelemetry export | 23, 81 | PROPOSED, not DECIDED | Partly (OTLP to loopback dashboard by default) |
| Data export (CSV, JSONL, Markdown, XLSX) | export framework | PROPOSED | Yes (`Bazaar.Server.Export*`) |
| Developer sandbox with a fake-data company | 80 section 7.5 (`DevSeed`) | PROPOSED | Code sandbox exists (`Bazaar.Server.DevSandbox*`); the fake company is not built |
| OpenAPI description of the HTTP routes | none | n/a | No |
| OAuth apps, third-party API keys | doc 80 tokens cover keys; OAuth none | n/a | No |

## 4. Gaps, ranked

1. **No credential an outsider can hold.** Doc 80's token model blocks MCP, CLI, A2A, any API key and the future SDK HTTP client. Build it first.
2. **MCP server and CLI** are designed in doc 80 and unbuilt. They are what most outside coding agents need.
3. **HTTP routes are undescribed.** An outsider cannot discover them without reading source.
4. **Agents cannot use outside MCP servers** (beyond the two special cases), a common developer expectation.
5. **No events out.** Outsiders can only poll, or subscribe over the full wire.
6. **Everything else** (CI action, editor extension, IaC, docs portal, collector-grade OTLP, dev sandbox company) is a wrapper around items 1 to 5 and waits on them.

## 5. Designs for the three gaps with no doc

### 5.1 OpenAPI description: `Bazaar.Server.OpenApi` [PROPOSED]

- A module that serves a generated OpenAPI 3.1 description of the HTTP routes at `GET /.well-known/bazaar/openapi.json`, beside the wire discovery route (doc 90 section 6): read-only, cacheable, under the status rate bucket, off switch for operators, reveals no user or secret data.
- Source is route metadata that each `*.Http` module registers through a small `IOpenApiContribution` in `Bazaar.Server.OpenApi.Abstractions` (path, verb, request and response types from `Bazaar.Contracts`, auth requirement, required capability). A module with no contribution is simply absent from the description. Nothing in Server or Contracts takes an OpenAPI dependency.
- A build step writes the same document to `docs/api/openapi.json` with a lock file, and a test fails when a route and its contribution drift (same pattern as `schema.lock.json`).
- The wire protocol keeps its own schema artifacts (doc 90 section 5). OpenAPI describes HTTP only and points at the wire schema for the socket.
- Proposed keys: `openapi.enabled` (default on, operator) and `openapi.public` (default off: description requires a token unless the operator opens it).

### 5.2 MCP client for agents: `Bazaar.Server.McpClient` [PROPOSED]

Lets an agent use tools from an outside MCP server (for example a docs or ticket server) without weakening doc 15.

- **Registration is an operator act.** An operator registers a server (name, transport: stdio child under the guest sandbox or HTTP, endpoint, credential reference). Agents cannot register servers. A server starts in `Quarantined` and needs an owner approval before any agent can see it, the same shape as doc 99 skills.
- **Tools enter the registry, not the model.** Each tool the server lists becomes a `ToolSpec` in the doc 80 registry under a namespaced name (`mcp.<server>.<tool>`), with a category chosen by the operator (default `MUTATING_STAGED` for anything not marked read-only by the operator). `ToolDispatcher` stays the only path from model output to side effects. Agents see a tool only with an explicit grant (doc 06 default grants stay read-only).
- **Results are external content.** Every result is hard-tainted and goes through the tool-result pipeline (doc 15, tool-hook chain) before a model sees it. Tool descriptions from the server are untrusted text and are pinned by digest on approval; a changed description or schema returns the server to `Quarantined`.
- **Credentials never reach the model or the guest.** The server's credential comes from the credential broker (doc 48) or a WAG grant (doc 97). Egress for HTTP servers goes through the egress decider.
- **Limits.** Per-server and per-agent rate limits, result size cap, call timeout, health through the Kodo contract, kill switch freezes all calls (doc 15).
- **Data (namespace `mcp-client`).** `mcp_server`, `mcp_server_tool` (name, digest, category, state) and `mcp_call_audit` by object id (no content). Names PROPOSED.
- Proposed keys: `mcpclient.enabled` (default off), `mcpclient.max_result_kib`, `mcpclient.call_timeout_seconds`.

### 5.3 Outbound events and webhooks: `Bazaar.Server.EventsOut` [PROPOSED]

- **Subscriptions are operator-created**, per endpoint: URL (HTTPS only), event types from an allowlist, optional filter by GC or project, a signing secret held by Identity. Off by default.
- **One event source.** Events come from the existing audit and notification vocabularies (docs 81, 94), as identifiers and metadata, never message bodies or Vault text. The module adds no third event system; it is a sink beside the audit sinks, using the same dispatcher and failure isolation.
- **Delivery.** HMAC-SHA256 over timestamp plus body in a header, a delivery id for dedupe, retries with backoff through Jobs, a dead-letter list the operator can replay, and an automatic pause after repeated failure. Responses are ignored (never parsed as instructions).
- **Egress.** Targets pass the egress decider; private and loopback ranges are refused unless the operator allows them per subscription.
- **Incident freeze** holds delivery (doc 49 hold seams) and the freeze reason is audited.
- Proposed keys: `events.out.enabled` (default off), `events.out.max_attempts`, `events.out.pause_after_failures`.

## 6. Build order

1. **Docs PRs** for 5.1 to 5.3 are folded into this doc; owner acceptance turns individual sections into their own docs.
2. **Tokens** (doc 80 sections 5.2, 5.6, 7): `Bazaar.Server.McpAccess` token store, issue wizard on desktop heads, revoke, audit. No MCP traffic yet.
3. **ToolRegistry and McpAccess server** (read-only categories first), then the `bazaar-agent` CLI as the stdio bridge (doc 80 section 5.4), then staged writes.
4. **OpenAPI** (5.1) and the SDK HTTP client (doc 95 gains a section for it; the SDK stays free of third-party types). Fix the SDK README target frameworks.
5. **EventsOut** (5.3).
6. **McpClient** (5.2), which needs the registry (step 3) and the credential broker.
7. **A2A** (doc 98) and **Skills** (doc 99), already designed, after tokens and the registry exist.
8. **Wrappers**, each a thin optional module or repo, only on request: GitHub Action around the CLI, editor extension around SDK and MCP, generated Python and TypeScript clients from the wire schema and OpenAPI, collector-grade OTLP with the mandatory key rule (doc 23), fake-company developer sandbox (doc 80 section 7.5), a static docs portal built from the specs. IaC (Terraform provider) only if operators ask.

## 7. Not proposed

- A hosted API gateway, a marketplace of third-party apps, or a web console. Bazaar is private by default and has no web client.
- LSP-style hooks. Editing lives in the Avalonia clients; outside editors use the SDK and MCP.
- An OAuth app model now. Scoped, owner-issued, expiring tokens fit a private instance. OAuth device flow can be added to the token module later for MCP clients that require it.

## 8. Open questions (owner)

1. Accept this map and the build order (tokens first)?
2. Is the OpenAPI description public by default, or token-gated (default proposed: token-gated)?
3. Should the CLI ship in the main release or as its own optional package?
4. Which generated client languages, if any, ship first (proposed: none until OpenAPI exists; then Python and TypeScript)?
5. Should an MCP-client tool ever default to `READ_ONLY`, or always `MUTATING_STAGED` until the operator says otherwise (proposed: the latter)?
6. Outbound events: allow private-range targets at all?
