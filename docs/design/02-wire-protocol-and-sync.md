# Wire Protocol and Sync

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 4
Depends on: 01-gc-data-model.md, 03-server-host-and-providers.md, 04-postgres-schema-and-migrations.md, 14-identity-service-and-passport.md, 15-security-taint-and-approvals.md, 32-remote-access-auth-and-privacy.md · Used by: 12-kanban-and-dependencies.md, 18-vault.md, 19-constellation-and-git-solar-system.md, 20-engine-integration-api.md, 21-github-integration.md, 22-email-subsystem.md, 23-observatory-and-usage.md, 26-fun-systems.md, 27-client-architecture.md, 28-windows-client.md, 29-android-client.md, 30-linux-client-and-packaging.md, 33-backup-dr-and-export.md, Bazaar.Sdk

## Purpose
Defines how clients talk to Bazaar.Server: one raw WebSocket per device, plus an authenticated HTTP surface for blobs, search and status. The server decides layout, unread state and what is shown; clients render.

## Decided inputs
- Raw WebSocket; Socket.io dropped (Bazaar.Server.md §3).
- Wire format [DECIDED 2026-10-25, owner, spike S6, DECISIONS-LOG round 15]: JSON via shared C# contracts with source-generated System.Text.Json. A non-.NET client is a fallback only (Rust). Owner 2026-11-19: this stays the default and the floor; further transports and codecs are optional modules, designed in doc 90 (Protobuf tooling allowed in the gRPC and Protobuf codec modules only).
- WebSocket for realtime; authenticated HTTP for blobs and search (round 6, C15). No pairing routes (owner, 2026-11-16).
- GC log: `gc_event`, `gc_message`, `gc_message_version` (full copy per version). Append-only, never purged, edits keep every version (round 1, C09).
- Per-GC gap-free sequence; hash partitions by `gc_id` from day 1 (round 1, C10). Append and `NOTIFY` in one transaction (doc 04).
- GC fan-out uses Postgres NOTIFY; presence deltas may come from the cache provider (Valkey on Linux, Garnet on Windows) (round 1, C07).
- Server does all compute; clients render. Layout stays server-side; clients switch posture variants locally (round 4, C17; round 5, C27).
- Push is a bare wake; content is fetched over the authenticated connection (round 5, C41).
- This doc owns the wire and status format and the protocol version scheme; doc 03 owns live/ready probes; doc 23 owns status contents (round 12, C40).
- Shared rate and quota defaults come from doc 15's table (round 10, C36). No inbound mail or webhook connections by default (round 8, C30).
- The narrow sign-in page is doc 32's (round 11, C42). Auth design belongs to docs 14 and 32.

## Design

**Connection and handshake [PROPOSED].** `wss://<operator host>/ws`, one socket per device; windows share it (Q3). Authenticate before any other traffic: credential in the upgrade `Authorization` header, or in the first `hello` within 5 s, else close. `hello` carries the version range, codecs, device id, device class, client build and optional cursors. The server runs `IConnectionAuthenticator` (failure: close 4401) and replies `welcome` with the chosen version and codec, principal, server time, heartbeat and limits, capability flags and UI revisions.

**Envelope.** Every frame is one envelope, with fixed fields so JSON and Protobuf carry the same shape. The payload is opaque to the transport.

| Field | Meaning |
|---|---|
| `v` | protocol major version |
| `t` | message type, e.g. `gc.message` |
| `k` | kind: `req`, `res`, `evt`, `err` |
| `id` | client-chosen id on `req` (also the idempotency key) |
| `re` | on `res`/`err`: the `id` answered |
| `s` | stream name (registry below) |
| `n` | sequence on a GC stream |
| `ts` | server time, UTC |
| `p` | payload |

Requests get exactly one `res` or `err`. A retried request with the same `id` returns the original result (ids kept per device for 24 h), so a send over a flaky link never posts twice. Server-originated changes are events with no reply.

**Sequence numbers.**
- Stream `gc:<id>` uses two gap-free counters on the `gc` row, both assigned inside the write transaction with `UPDATE ... RETURNING` (doc 04). Rollbacks leave no gaps.
  - `n`: every `gc_event` row (messages, system and other events).
  - `ev` [PROPOSED, Q1]: every new message version. Edits are versions, not log entries, so an edit takes no `n`. The `gc.message` event for an edit carries the message's `n` and the new version's `ev`.
- A client's per-GC cursor is the pair `(n, ev)`.
- Implementation (GLUE, 2026-10-26; DECISIONS-LOG): `n` is the message's first event seq and `ev` is the seq of the event that wrote the current version, so the two counters come from the one log and no separate counter is kept. Question 1 is answered by this mapping, pending owner review.
- Other streams are state, not history. Each carries a `revision`; clients take a snapshot on subscribe, then deltas, and re-fetch on any doubt.

**Stream registry [PROPOSED].** A stream is state unless listed here as a log.

| Stream | Kind | Owner doc |
|---|---|---|
| `gc:<id>` | log (`n`, `ev`), replayed | 01, 04 |
| `board:<id>` | state, `revision`; snapshot plus revision resync (doc 12 calls it "the board stream") | 12 |
| `presence` | state; deltas via cache provider; also carries ephemeral typing deltas [PROPOSED] | 23, 02 (Typing signal) |
| `ui` | state, `ui.changed` | 27 |
| `graph:<id>` | state; carries `GraphSnapshot` and `LayoutFrame` entries (each with `GraphVersion`). `FocusRequest` is a client command, not a stream entry | 19 |
| `pane` | state (server-streamed agent terminal panes) | 20 |
| `approvals` | state (pending owner and Tier 2 decisions) | 15 |
| `engine.relay` | state, no snapshot, no replay (server-to-client relay requests, owner's Windows desktop device only; the stream gate admits only the owner and the relay adapters re-check the Windows device class, `EngineRelayStreamGate` in `Bazaar.Server.EngineRelay`) [PROPOSED, 2026-11-18, coordinator brief] | 20 |

**Server-to-client relay requests [PROPOSED, 2026-11-18, coordinator brief].** The wire has no server-to-client request, and this adds none. A relay request is a server `evt` of type `engine.relay.request` on stream `engine.relay`, payload `{ relayId, deadline, call: { grantId, studioId, tool, args } }`. The client answers with an ordinary client `req` of type `engine.relay.result`, payload `{ relayId, result: { grantId, ok, payload } }`, idempotent by envelope id like any request. Rules: the stream is subscribable only by the owner's Windows desktop device; a result is accepted only from the device the event went to and only once; an unknown, expired or foreign `relayId` is ignored and answered `err`; with no connected target the server call fails `Unavailable` at once and nothing is queued; the deadline defaults to 60 s (`engine.relay.timeout_seconds`, doc 20); on connection close every relay pending on it fails `Unavailable`. The event is not replayed after a reconnect: a client drops events past `deadline`, and the server has already failed the call. Wire names are `EngineRelayWire` in `Bazaar.Contracts.Engines`. **Frames (PROPOSED, 2026-11-22):** the codecs refuse open-ended JSON values (doc 90), so the payloads are the registered records `EngineRelayRequestFrame` and `EngineRelayResultFrame`, where `args` and `payload` travel as JSON text (`argsJson`, `payloadJson`); `EngineRelayFrameMapping` converts to and from the domain records. The message types are `WireTypes.EngineRelayRequest` and `WireTypes.EngineRelayResult`. **Grant check verb (PROPOSED, 2026-11-22, coordinator-approved):** `engine.grant.verify` is an ordinary client `req` with payload `EngineGrantVerifyRequest { grantId, tool, riskClass }` and reply `EngineGrantVerifyReply { covers }`. The client asks it before running a relayed call; it fails closed. The server answers `covers: true` only when the tool is known in the Studio tool catalogue at exactly that risk class and the relay broker holds a live pending call on the asking device with exactly that grant id and tool. A non-target connection gets `unauthorized`; any wire error means the client refuses the call. The message type is `WireTypes.EngineGrantVerify`.

**Subscriptions.** `subscribe { streams: [{ s, after, editAfter }] }`. The server checks access per stream (membership; DM rules: owner reads all, others by granted access) and replies `ok`, `denied` or `resync` per stream. Access is rechecked on subscribe and on membership change (`stream.revoked`).

**Replay after reconnect [PROPOSED].**
1. The client sends `after` (last `n` applied) and `editAfter` (last `ev` applied).
2. The server buffers live events, replays Postgres pages (default 200): entries with `n > after`, and the current version of each message with `ev > editAfter`. Older versions come through `gc.history`. It splices to live once contiguous. Clients drop anything already applied.
3. A gap over the cutoff (`wire.replay_cutoff_entries`, default 2,000 entries and versions) gets `resync { latestN, latestEv, unread, tail }`: the last 100 entries plus unread counts. The client pages back with `gc.history { before, limit }` and marks a hole.

**Replay and fork requests [PROPOSED, doc 26 section 4].** Request and reply pairs, no stream and no live splice. Both are read-only on the log.
- `replay.frame { gc, seq, mode? }` returns `replay.frame.result { gc, seq, head, frame }`. `seq` above the viewer's grant is clamped to the grant and the reply carries the clamped `seq`; the head reported is the viewer's visible head, never the true head. `frame` mirrors the server's `ReplayFrame`: messages at their latest version at or below `seq` (viewer-filtered), and the Kanban, Vault, Soul and reputation parts, each `available { value }` or `unavailable { reason }`. A GC the viewer cannot read returns `err not_found`, the same as `gc.history` (the wire has no `denied` code).
- `coworker.escalate { correlationId, kind, input, maxOutputTokens }` [PROPOSED, owner chose the message on 2026-12-09; shape in doc 31 Questions 7] returns `coworker.escalate.result { correlationId, text, tier, error? }` with `tier` `cloud`. The server runs it through the gateway (doc 05) as an ordinary call. Content leaves the device, so the client sends it only under `coworker.escalation.mode`, and refuses rather than queues when offline. The server handler is not built yet.
- `replay.points { gc, afterSeq?, limit?, bucketSeconds? }` [PROPOSED] returns `replay.points.result { gc, points, next?, head }`, where each point is `{ seq, at, kind, label }` and `seq` is what `replay.frame` takes. Kinds: `message`, `edit`, `quarantine`, `event`, and `audit` (owner only). With `bucketSeconds` the list is thinned to the last event of each bucket. `next` is the `afterSeq` for the next page. Labels never carry payloads. Same `not_found` rule as `replay.frame`.
- `replay.fork { gc, seq, requestId }` returns `replay.fork.result { newGc, vaultCommit?, created }`. It is idempotent on `(gc, effective seq, requestId)`; a repeat returns the first result with `created: false`. No messages are copied. Needs the viewer's right to create a project GC.
- A replay request counts against the `gc.history` rate bucket. Unknown fields are ignored (versioning rule above).

**Heartbeats.** Server ping every 20 s; any frame counts as liveness; 60 s of silence closes the socket. Clients send app-level `ping` (the .NET `ClientWebSocket` behaviour on Android is unverified) and reconnect with jittered backoff from 1 s to `wire.reconnect_backoff_max_s` (60 s).

**Message post references [PROPOSED, owner acceptance pending, 2026-12-06].** The GC post request (`gc.post`, 01) gains an optional `refs` list of `{ kind, id, mediaType? }`. Only identifiers travel on the socket: blob bytes still go over `POST /blobs` first, and the post names the returned hash. The request stays idempotent on `client_msg_id`, and a retry returns the same event with the same references. Adding the optional field is a wire-schema change that lands with the code, after acceptance.

**Backpressure [PROPOSED].** Each connection has a bounded outbound queue (default 1,000 events). On overflow the server stops live delivery for the slow streams and sends `lagged { s, lastSent }`; the client resubscribes from its cursor, so nothing is lost. Inbound: 256 KiB max frame (attachments never travel on the socket), a request rate limit, 32 in-flight requests, `err rate_limited` with `retryAfter`. Compression is off until measured. **Slow reader [PROPOSED].** The queue is also bounded in bytes: events stop at `wire.outbound_queue_max_kib` (default 2048, settings may only tighten it, the same floor rule as the other wire limits); replies and control frames (`ping`, `lagged`) may use the same amount again and at most `wire.outbound_queue_max` + 1024 frames. A peer that lets the queue pass that hard cap is closed with 4413 (slow reader) instead of being buffered without limit. `QueuedBytes` and `QueuedFrames` on the connection are the gauges. The replies remembered for idempotent retries are bounded in bytes too (`wire.idempotency_cache_max_mib`, default 32, oldest forgotten first; a retry of a forgotten id runs again). Owner to confirm the 4413 code and the defaults.

**Versioning [PROPOSED].** Version is `major.minor`. Minors only add optional fields, event types and capability flags; receivers ignore unknown fields and events; an unknown request returns `err unsupported`. The server supports the current and previous major. With no overlap, `welcome` carries `upgrade_required` and the minimum build, then the socket closes with 4426.

**Welcome compatibility fields [PROPOSED].** `welcome` ends with two optional fields, added as a minor change (older clients ignore them; a `welcome` without them still decodes, with both read as null): `schemaVersion` (string, the server's database schema version from doc 04, so a client updater can judge whether a build fits; not the wire `SchemaHash` of doc 90, which identifies the wire schema) and `previousMajorSupported` (bool, the effective value of `wire.previous_major_supported`). The server fills `previousMajorSupported` on every `welcome`, including the `upgrade_required` one. `schemaVersion` is the schema identity defined in doc 04 (`sha256:` plus the digest of the sorted `namespace:highest-migration` pairs), supplied by the optional `Bazaar.Server.SchemaIdentity` module; it stays null when no such module is registered or the history is not readable yet, which clients treat as unknown (fail closed). `Bazaar.Contracts` exposes a pure `WelcomeCompatibility` mapping (`major.minor` strings, unknown as null) for client heads. The fields from doc 90 (`Offers`, `OfferHash`, `SchemaHash`) land later and are appended after these; whichever change merges second merges main.

**Protocol minor 1.3 [PROPOSED, 2026-11-30].** `WireProtocol.Minor` is raised from 2 to 3 for the additive changes since 1.2: `gc.reactions` reply paging (`GcReactionsReply.NextAfterN`, optional trailing field) and the new `gc.archive` / `gc.unarchive` request and result types. No major bump: nothing published changed or was removed, and older receivers ignore the new optional field and answer an unknown request with `err unsupported`. A client that wants reactions paging or archive entry points checks the `welcome` minor (the `WelcomeCompatibility` mapping).

**Protocol minor 1.4 [PROPOSED, 2026-11-30].** `WireProtocol.Minor` is raised from 3 to 4 for one additive field: `GcSend.MentionSpans` (optional trailing list of `WireMentionSpan {Start, Length, PrincipalId}`, doc 01 "Mentions"). Offsets are UTF-16 code units of the text as sent. No major bump: an older server ignores the unknown field and keeps the id-only behaviour, and an older client simply never sends it. A client that wants spans checks the `welcome` minor is at least 4.

**Protocol minor 1.5 [PROPOSED, 2026-12-13].** `WireProtocol.Minor` is raised from 4 to 5 for one additive message pair: `gc.members` (see GC members below). No major bump: an older server answers the unknown type with an unsupported error, which a head treats as "no roster" (mentions stay plain text), and an older client never asks.

**GC message badge fields [PROPOSED, 2026-11-30].** So a client can draw the author role badge, the model badge and the cost chip (CLAUDE.md, Discord-style GC messages; doc 23 cost chip; doc 07 and doc 24 agent role and model label) without a lookup per message, `gc.message` (and so every `gc.history` page, `resync` tail and replay entry) ends with five optional fields, added as a minor change (protocol 1.1; older clients ignore them, and a frame without them still decodes with all four read as null). `authorRole` (string): `owner` or `human` for those principals, and the agent row's free-text role (doc 24) for an agent; null when the role is unknown or unset. `authorModel` (string): the agent row's short model label such as `Haiku 5.5` (doc 24, agent model label), agents only; null for the owner and humans and for an agent with no label. `costAmount` (decimal) and `costUnit` (string, `usd` for gateway usage priced in dollars): what the turn that wrote the message cost, from doc 23 usage; both null together when unknown, never zero for unknown. Cost comes from the message row's `turn_id` (doc 01, "Turn link on a message", PROPOSED): the server prices the usage rows of that agent turn at read time (doc 23) and sends the total, summed over the turn's calls. A message with no `turn_id` (a human, owner or system message, or any message from before the column existed), a turn with no usage rows, and a turn with any unpriced call send both null, because a partial sum would understate the cost. The fields are display data filled by the server when it reads the log (never stored in `gc_message`, never client input), and an agent's role or model changing later shows on the next read, not retroactively on cached frames. `authorName` (string, added 2026-11-30 [PROPOSED]): the author's display name, so a client that has no member list for the author still shows a name and never a raw id: the agent row's name (doc 24), or the `human` row's display name (doc 32) for the owner and humans; null when unknown (system and bridge authors, or a principal the server has no name for). Author presence at send time is not carried: presence is live state of its own `presence` stream (doc 23), not message history, so a client takes the author's current presence from that stream.

**Message version history route [PROPOSED, 2026-11-30].** `GET /gc/{gcId}/messages/{messageId}/versions` returns every version of one message for the "edited" history view (doc 01: edits keep every version, history openable). It uses the same guard as the other module routes (bearer 401, plaintext 403, rate bucket 429). The viewer must hold a full read grant on the GC (member, or the owner reading any GC including DMs, doc 01), else 403; an unknown message in a readable GC answers 404. Reply 200 `{ "messageId", "gcId", "edited", "versions": [ { "versionNo", "text", "editedAt", "editorId" } ] }`, versions oldest to newest, camelCase keys. A withdrawn import version keeps its stored text in history, as in doc 01. A chain that fails the `MessageHistoryReader` checks answers 500 `history_corrupt` and never a partial list.

**Server-driven layout [PROPOSED].**
- `ui.get { deviceClass, viewport, posture }` returns a `UiProfile`: start-screen widgets, navigation, palette commands, theme reference, overrides and preferences. It carries a variant for every posture the server supports (folded, unfolded, half-open), so the client switches locally with no round trip (C27).
- `ui.changed { revision }` follows any change; `prefs.set` is validated and stored by the server.
- Unknown widget types render as a placeholder.
- **`UiProfile` shape [PROPOSED, 2026-11-30; wire 1.2, additive].** Request `ui.get { deviceClass, viewport: { width, height }, posture }` (all three are hints used to pick the variant set; the reply still carries every posture). Reply `UiProfile { revision, deviceClass, theme: { name, revision }, variants, startScreen, navigation, commands, overrides, preferences }`.
  - `revision` is a strictly increasing number per person and device class. `ui.changed { revision }` announces a new one; the client calls `ui.get` when its cached revision is lower.
  - `variants` holds one entry per posture the server supports: `{ posture, nodes }`. `posture` is a string (`folded`, `unfolded`, `half-open`, and `compact`, `regular` or `wide` as the width-class fallback of doc 27 question 8); an unknown posture is kept and never selected. `nodes` is the layout tree flattened in depth-first order: `{ id, parentId, container, paneKind, paneId }`, where `parentId` is null for the root, `container` is `split`, `stack`, `tabs` or `dock` for a container (null for a leaf), and a leaf has `paneKind` and `paneId`. A flat list keeps every codec free of recursive types. Rules for unknown containers and leaves are doc 27's (children stack vertically; a placeholder card).
  - `startScreen` is a list of `{ id, kind, config }` widgets, `navigation` a list of `{ id, title, paneKind }`, `commands` a list of `{ id, title, mnemonic, keywords }` (doc 27 command registry), `overrides` the per-device layout and theme overrides and `preferences` the person's settings, both lists of `{ key, value }` with the canonical string value of `prefs.set` (the wire has no map type). `config` is a JSON string the widget's own module reads; the host never interprets it. All strings are display or id text; the profile never carries GC content, message bodies or counters.
  - **Cache.** The client stores the last profile and the time it was saved, atomically (temp file, then rename), and discards a corrupt file silently (doc 27, offline cold start). The cache holds the profile only.
- **`prefs.set` payload [PROPOSED, 2026-11-20].** Request `prefs.set { key, value }`. `key` is a dotted settings-registry key (doc 03) whose registry entry allows a person to change it; `value` is the canonical string form the registry defines (`true`/`false`, a decimal whole number, a choice name, or text). The envelope `id` is the idempotency key, so a retry after a dropped reply changes nothing twice. The server checks the key, the value against the registry type, range, choices and length, and the caller's right to change that key, then stores it for that person and audits it (doc 15). Reply `{ revision }` with the new profile revision, or `err bad_request` (an unknown key, or a value that fails the registry rule), or `err not_found` (the registry does not let this person change that key; denied and missing look the same). One key per request; the client sends them in the order the person made them. The server never merges a stale value: the last accepted request for a key wins, and `ui.changed` tells other devices. A device that was offline keeps its changes pending and sends them on reconnect, then applies the server's `ui.get` for anything it did not change locally.
- The client caches the last profile with its revision, plus a minimal built-in fallback shell owned by doc 27, for an offline cold start. The cache never holds GC content. Theme files are served by revision; doc 27 owns the format.

**Authenticated HTTP surface [PROPOSED].** Same TLS and credential as the socket, on a separate listener so its limits do not share a bucket with `/ws`. The authentication step (transport check, bearer, expiry, rate bucket) is the `IHttpCallerAuthenticator` port in `Bazaar.Server.Http.Auth.Abstractions`, implemented by the module `Bazaar.Server.Http.Auth`; modules guard routes with `HttpCallerGuard`, and with no authenticator registered every guarded route answers 503.

| Route | Purpose | Semantics owned by |
|---|---|---|
| `POST /blobs` | Chunked, resumable upload; returns content hash; size limit per doc 01 | 01 |
| `GET /blobs/{hash}` | Range-capable download; a non-viewer gets "not found" | 01 |
| `GET /vault/search` | Paged search over Vault blocks, filtered to the viewer | 18 |
| `GET /community/log` | Owner-only keyset-paged community action log (agentId, platform, limit, cursor); never returns body text [PROPOSED] | 36 |
| `GET /community/drafts/{id}` | Owner-only review card (`DraftReviewCardDto`) of one community draft [PROPOSED] | 36 |
| `GET /community/drafts?status=pending` | Owner-only list of open pending drafts as review cards, newest first (`limit` 1 to 100) [PROPOSED] | 36 |
| `POST /community/drafts/{id}/decision` | Signed owner decision on a community draft-review card [PROPOSED] | 36 |
| Sign-in and handoff routes | Three routes, off by default, no content | 32 |
| `POST /auth/refresh`, `GET /auth/whoami`, `POST /auth/signout` | Token refresh; the signed-in person behind an access token; sign this device out (`whoami` and `signout` are PROPOSED, built in their PRs) | 32 (section 5) |
| Provisioning routes `POST /setup/plans`, `POST /setup/plans/{hash}/apply`, `GET /setup/status` | JSON only, own rate bucket; bootstrap code plus loopback before the owner exists, then the owner role only; not sign-in routes | 45 (section 1.9) |
| `POST /hooks/github/{opaque}` | Optional webhook, only behind an operator tunnel | 21 |
| `GET /gc/{gcId}/messages/{messageId}/versions` | Every version of one message, oldest first; members and the owner only [PROPOSED] | 01 |
| `GET /settings` | Owner-only read of the settings registry with current values [PROPOSED] | 03 |
| `PUT /settings/{key}` | Owner-only write of one client-writable install-scope setting; body `{ "value": <json> }` [PROPOSED, owner sign-off pending] | 03 |
| `GET /dashboard/since-last-seen?since=<ISO-8601>` | Start-screen dashboard (see below); owner or any signed-in caller, counters only [PROPOSED] | 28, 27 |
| `GET /status` | Status page: format here, contents in 23 | 23 |

**Since-last-seen dashboard [PROPOSED].** `GET /dashboard/since-last-seen` (optional `since`, ISO-8601; a malformed value is 400 `bad_since`) answers the one "since last seen" query that doc 28 gives the Windows start screen. The body is the dashboard pane model: `{ "sections": [ { "title": "...", "items": [ { "label": "...", "value": "..." } ] } ] }`, values as strings and counts as plain integers (for example `"3"`), never message bodies (doc 27 offline rule). Each section comes from a pluggable source that the owning module registers (`IDashboardSectionSource` in `Bazaar.Server.Dashboard.Abstractions`); the `Bazaar.Server.Dashboard` module assembles whatever is registered, ordered by the setting `client.dashboard.order` (default `awaiting_you, unread_mentions, agents_kanban, build_health_usage`, doc 27), and leaves out a source that has nothing or fails. Unread GCs, messages and mentions come from the GC catch-up read (doc 01), whose read position is authoritative, so `since` is advisory for that section. Same TLS, credential and HTTP rate bucket as the other routes. Three more sources fill the other sections [PROPOSED]. Each is its own module with its own manifest and answers counters only (no titles, no message bodies):

- `Bazaar.Server.Dashboard.AwaitingYou` (section id `awaiting_you`, title "Awaiting you", owner only; any other caller gets no section). Items: "Approvals pending" (rows of `approval` with status `pending` that have not expired), "Account requests" (account-approval requests whose latest decision is `needs_owner`), "Cards in Review" (cards in column Review whose gate is `owner` and that have no owner approval yet; this is where an agent's pull request waits for the owner's signed merge, doc 21), "Agents in the Psych Ward" (active stays, doc 26). The count of an unsupported item is left out, not shown as 0, when its module is not installed.
- `Bazaar.Server.Dashboard.AgentsKanban` (section id `agents_kanban`, title "Agents and Kanban", any signed-in caller). Items: "Agents on shift" and "Agents resting" (from the presence row, doc 06 and 09), cards per open column "Ready", "In progress", "Review", "Done since last seen" (cards moved to Done after `since`, default the last 24 hours when `since` is absent), and "Loop-guard trips since last seen" (`guard_event` rows after the same instant, doc 06).
- `Bazaar.Server.Dashboard.BuildUsage` (section id `build_health_usage`, two sections). "Build health" (any signed-in caller): "Projects tracked", "Projects with alerts", "Builds in window", "Build pass rate" from the project health report (doc 25); a project with no recorded build is a gap and is never read as a pass, so with no builds the pass rate reads "no builds recorded". "Usage today" (owner only): "Calls today", "Tokens today", "Estimated cost today" and "Lanes near limit" from the Observatory (doc 23). The cost is the Observatory's number with its estimate label; the dashboard never shows a spend-cap percentage (doc 23, Spend against the tier cap).

SQL for the first two lives in the provider module `Bazaar.Server.Dashboard.Postgres`; the neutral modules read through their own reader interfaces, so any subset of the four modules still works, and a source whose backing module is not installed leaves its section out. The window for "since last seen" counters is advisory in the same way as for the unread section.

**Status endpoint [PROPOSED].** `GET /status` returns JSON with a `schema` integer, server and protocol versions, and doc 23's sections, plus a minimal HTML view of the same JSON. It never includes GC, Vault or agent names. Probes are not served here: doc 03 owns `/health/live` and `/health/ready`; there is no `/healthz`. Bind address and token requirement are settings (`wire.status_bind_address`, `wire.status_require_token`; table below).

**Settings read route [PROPOSED].** `GET /settings` lets the desktop settings pane (doc 27 WP16, `Bazaar.Client.Settings`) list the registry that doc 03 owns. It runs behind the same host guard as the other routes (TLS rule, bearer credential, HTTP rate bucket), and only the owner principal may call it (401 without a valid credential, 403 for any other principal). The list is read-only: it returns every registered key with its stored value and the actor, and changes nothing. The body is JSON, `{ "actor": { "id", "roles": ["owner", "operator"] }, "settings": [ { "name", "scope", "whoMayChange", "approvalTier", "description", "valueType", "choices", "defaultJson", "valueJson", "clientWritable" } ] }`. `valueJson` is the stored value as JSON text, or null when the key is unset and the default applies; only install-scope values are stored, so other scopes always read null. The route fails closed [PROPOSED]: a key is returned (definition and value) only when a module declared it client-visible through `IClientVisibleSettings` (`Bazaar.Server.Settings.Abstractions`; modules call `services.AddClientVisibleSettings("a.b.c", ...)`; the default is empty, so nothing is listed until a module declares keys). A `ClientVisible` flag on `SettingDefinition` in module.settings is the follow-up that replaces this seam. As an extra net that can only remove more, a declared key whose name marks it as holding a secret (a segment such as `secret`, `token`, `password`, `passphrase` or `apikey`) is still left out entirely (credentials stay in the Identity Service, doc 03; a key may hold only a `secret://bazaar/` reference). The server module is `Bazaar.Server.Settings.Http` (a part of `Bazaar.Server.Settings`); the client is `HttpSettingsClient` in `Bazaar.Client.Settings`. **Settings write route [PROPOSED, owner sign-off of this section pending].** `PUT /settings/{key}` writes one value, with the body `{ "value": <json> }` (at most 16 KiB). It runs behind the same host guard as the list (TLS rule, bearer credential, HTTP rate bucket; `HttpCallerGuard.Guarded`), and only the owner principal may call it (401 without a credential, 403 for any other principal, before the key is looked at). A key is writable only when a module declared it both client-visible (`IClientVisibleSettings`) and client-writable (`IClientWritableSettings`; modules call `services.AddClientWritableSettings("a.b.c", ...)`, a separate declaration whose default is empty, so nothing is writable until a module says so). A `ClientWritable` flag next to `ClientVisible` on `SettingDefinition` in module.settings is the owner-pending follow-up that replaces this seam; that module is not edited here. Every other case answers one empty 404: an undeclared key, a visible key that is not writable, a registry key that is not install scope, a secret-named key (same filter as the list), and any `security.*` key (the doc 15 floors are never written from a client; `AddClientWritableSettings` throws if a module names one). The route never says whether an undeclared key exists, and the key check runs before the body is read, so no 400, 413 or 422 can reveal it. The value goes to `ISettingStore.SetJsonAsync` with the owner as actor and install scope, so the registry's own type check, validator (which carries the floors, so a value that loosens one is refused), role check and approval tier apply, and the store audits the attempt (doc 15 `audit_log`: accepted, held and rejected writes each write one entry). Answers: 200 `{ "key", "outcome": "accepted" }`; 202 `{ "outcome": "pending_approval", "reason" }` when the key needs Tier 2 approval (nothing is stored); 422 `{ "outcome": "rejected", "reason" }` for a wrong type, a range or floor breach, or a role that may not change the key; 400 for a body that is not an object with a `value`; 413 for an oversized body; 503 when the store is not composed. The value is never echoed. The host's method gate allows PUT on `/settings/{key}` only. `HttpSettingsClient.SetAsync` (the `ISettingsClient` write) sends the PUT and maps 200, 202 and 422 to Accepted, PendingApproval and Rejected; a 404 or 403 becomes a plain "cannot be changed from here" refusal. The client treats a key as editable only when the list marks it `clientWritable`, and still leaves type, range and floors to the server.

**Reactions on the wire [PROPOSED].** The log rules are in doc 01 (Reactions). Three message types, all in the `gc.` family:
- `gc.react` (req): `{ gcId, targetN, emoji, add }`. `targetN` is the message's `n`; `add` false removes. The envelope `id` is the idempotency key and becomes the event's `client_msg_id`. The `res` is `{ n, changed }`: the reaction event's seq, and whether anything was written (`changed` false is a no-op; `n` is then the seq of the event in effect, or 0). Errors: `not_found` (no access, unknown GC or target; indistinguishable), `bad_request` (bad emoji, over a limit, archived), `rate_limited` with `retryAfter`.
- `gc.reactions` (req): `{ gcId, afterN? }`; `res`: `{ items: [{ targetN, emoji, by: [principalId...] }], nextAfterN? }`, the folded current state for messages with `n` greater than `afterN` when given, else for every message. This is how a client fills reactions on open, on reconnect and after `resync`. [PROPOSED, owner decides] `nextAfterN` is an optional field added at the end (additive; an old client ignores it and an old server never sets it). It is absent when the reply is complete. When the GC has more reaction events than the operator's `ReplyMaxRows` cap, the reply holds only whole messages up to and including `nextAfterN` and the client repeats the request with `afterN` set to it until it is absent. Ordering is by message `n`, so the pages are disjoint and concatenate to the full state.
- `gc.archive` (req) [PROPOSED, owner decides]: `{ gcId }`; `res`: `{ n }`, the seq of the `system` event that archived the GC. The owner or the GC creator (`gc.created_by`) may archive [PROPOSED, owner pending]. The envelope `id` is the idempotency key. Errors: `not_found` (no read access or unknown GC), `bad_request` (not permitted, already archived, no request id). Nothing is deleted; children are not archived. Added as a new message type (additive).
- `gc.unarchive` (req) [PROPOSED, owner decides]: `{ gcId }`; `res`: `{ n }`, the seq of the `system` event that unarchived the GC. The owner always may; any active member with the `member` role may when `gc.unarchive_policy` is `any-member` (doc 01 settings; default `owner`; fails closed to `owner` if the setting cannot be read). Errors as for `gc.archive`, with `bad_request` also when the GC is not archived.
- `gc.reaction` (evt, stream `gc:<id>`, `n` = the reaction event's seq): `{ gcId, targetN, emoji, by, add, ts }`. The server pushes it, after commit, to every connection subscribed to that GC stream. It is live-only in v1: the GC stream's replay carries message entries, so a reaction seq is a hole in `n` that the client skips, and a client that was offline gets the state from `gc.reactions`. Delivery is best-effort; the log is the truth.

**GC list [PROPOSED].** `gc.list` (req) answers "which GCs am I in, and which one opens by default", so a client with only a session can open a chat without an id in its config. Payloads: request `{ limit, includeThinking }`; reply `{ items: [{ gcId, title, kind, memberCount, headSeq, lastActivityTs }], hasMore, defaultGcId }`.
**GC members [PROPOSED, wire 1.5; owner confirmation pending].** `gc.members` (req) answers "who is in this chat", so a head can turn a typed `@name` into a mention span (doc 01, Mentions). Payloads: request `{ gcId }`; reply `{ items: [{ principalId, name, kind, role }] }` with `kind` `agent` or `human` (the owner is a human), `role` `member` or `observer`, `name` the agent's name or the person's display name (null when the server does not know one), ordered by name then id. It lists active members only (a member who left is not listed). Only a caller with full read access to the GC gets an answer; a stranger, a former member, a DM reader on a limited grant and a missing GC all get `not_found`. Additive, so the protocol minor goes to 5.
- `limit` is 1 to 200 (`bad_request` outside that; there is no paging cursor in v1, so a caller with more GCs than the cap sees the most recently active ones and `hasMore` true). `includeThinking` defaults false.
- Access: the list is the caller's own current memberships and nothing else (an active `gc_member_current` row, no `left_seq`), for every principal including the owner. The owner's read-everything right (doc 01) is not a list: it reaches a GC by id, so the list never reveals a GC the caller is not in. A DM therefore appears only to its members. A GC the caller left, an access-request grant (DM and Thinking GC grants read forward but are not memberships) and archived GCs (doc 01: excluded from default lists) are not listed. Thinking GCs are left out unless `includeThinking` is true; when included they carry `kind: "thinking"` and, as everywhere, only their owning agent has a member row. It fails closed: an unauthenticated connection never reaches a handler (the hello fails with close 4401), and any read failure is `internal` with no partial list.
- `kind` is the GC's type key as stored (`general`, `dm`, `thinking`, `project`, ...; doc 01 types table). `title` is the stored GC title. `lastActivityTs` is the time of the GC's last log entry (null for a GC with none); `headSeq` is its last seq. Items are ordered by `lastActivityTs` descending, then `gcId`.
- `defaultGcId` is [PROPOSED] and uses setting `gc.default_gc_rule`: `most_recently_active` (default) picks the first item by that order whose kind is not `dm`, `thinking`, `ward` or `vent` (private or recovery GCs are never an automatic landing place), among the caller's non-archived memberships (the whole membership set, not only the returned page); `none` always returns null. It is null when nothing qualifies. A client may ignore it. Unread counts are not part of this reply; clients get them from `resync` and `gc.read` cursors.
- Rate limit: the connection's request budget (`wire.inflight_requests_max`), like `gc.history`; the call is one indexed read.

**Typing signal [PROPOSED].** A typing signal is ephemeral presence, not history: it is never written to Postgres, never replayed and never part of the GC log.
- `gc.typing` (req): `{ gcId, typing }`. `typing: true` is a start or refresh, `false` an explicit stop. Authorisation is the same as for posting: only a member who may write in the GC. The `res` is `{ accepted }`.
- `erasure.erase` (req) [PROPOSED, owner pending; the trigger for doc 01 C01 and the doc 15 approvals, which are DECIDED]: `{ personId, approvalId, deviceId, issuedAt, expiresAt, nonce, signature }`. Owner only (any other principal gets `unauthorized`). The server rebuilds the owner payload (action `erasure.erase`, args hash over `personId`, signer = the authenticated owner) and checks the signature with the shared owner-signature verifier before anything is destroyed. The `res` is `{ status, complete, tombstonedGcs, failures }` with `status` one of `refused` (nothing erased; the same answer for every approval failure), `held` (a legal hold covers the person), `done`, or `incomplete` (a repeat run completes what is missing). It is a mechanical result, not a legal finding.
- The server answers `accepted: false` and drops the signal (no error, no event) when the same principal sent one for that GC less than `wire.typing_min_interval_s` ago, except a stop, which is always taken. Clients should refresh about every `wire.typing_ttl_s / 2` seconds while the person types.
- The server pushes `presence.update` (evt, stream `presence`) with the payload `{ kind: "typing", gcId, principalId, typing, ttlMs }` to connections subscribed to `gc:<id>`, other than the sender's own principal; access was checked when they subscribed and ends with `stream.revoked`. It is not sent to connections that are only subscribed to `presence`.
- A receiver treats a typing signal as expired `ttlMs` after it arrives (default `wire.typing_ttl_s`, 5 s) unless refreshed, and clears it when a message from that principal arrives or on `typing: false`. The server holds a short in-memory record only to rate-limit and to prune; a restart loses it, which costs a few seconds of indicator and nothing else.
- Agents may send it (the runtime sends it while a turn is drafting; it is a hint, never a status of record: doc 23's activity is the status). Typing never wakes an agent, is never in an agent's context and never counts as presence for the work-life simulation.
- Privacy: the signal names the GC and the person to members who can already read that GC and to nobody else; it carries no text.

**Android [PROPOSED].** The socket is held only while the app is foreground or unfolded. Otherwise:
1. The server sees a wake-worthy event (`mention`, `dm`, `owner_decision`; `quota` if opted in) for a device without a live socket and calls `IPushNotifier.WakeAsync`, coalesced to one per device per `wire.push_wake_coalesce_s` (30 s).
2. The app opens a short-lived socket, runs `hello` and `subscribe` with its cursors, builds the local notification and closes.
3. Tokens are registered with `device.registerPush`; provider adapters belong to doc 29.

Late or repeated wakes are harmless because the cursor makes the fetch idempotent. A `dataSync` service is never the notification path.

## Data and interfaces

```csharp
record Envelope(int V, string T, EnvelopeKind K, string? Id, string? Re, string? S, long? N, DateTimeOffset? Ts, ReadOnlyMemory<byte> P); // Ts absent on client frames
interface IWireCodec { string Name { get; } bool IsBinary { get; }
  void Encode(in Envelope e, IBufferWriter<byte> w); Envelope Decode(ReadOnlySpan<byte> frame);   // Decode throws WireFormatException (close 4400)
  ReadOnlyMemory<byte> EncodePayload<T>(T payload); T DecodePayload<T>(in Envelope e); }
interface IConnectionAuthenticator { ValueTask<AuthResult> AuthenticateAsync(HelloCredential cred, DeviceInfo device, CancellationToken ct); }
record AuthResult(bool Ok, PrincipalRef? Principal, string? DeviceId, DateTimeOffset? ExpiresAt, string? Reason);
interface IPushNotifier { Task WakeAsync(string deviceId, WakeHint hint, CancellationToken ct); }
record WakeHint(string Kind); // kind only: no gc id, no seq, no text (C41)
```



Board messages [DECIDED 2026-11-16, owner delegation; shape in doc 12, Card revision and client move command]: `board.snapshot` is answered with a snapshot whose cards each carry a `revision` (the task version). `board.move` is an owner-only request carrying project id, card id, target state and the expected revision. It is answered with a `KanbanMoveReply` whose `status` is `applied`, `conflict`, `refused` or `invalid`. A move outcome is a reply, not an error; a schema failure is `bad_request`.

Codec is chosen in `hello`/`welcome`: text frames JSON; other codecs and transports are optional modules negotiated per connection (doc 90; S6 chose JSON as the default and the floor). Optional server bookkeeping: `device_cursor(device_id, stream, applied_n, applied_ev)`; the client's cursor is authoritative for replay.

Close codes: 1001 going away (the server is stopping: it closes every live socket at once and answers new upgrades with 503 until the stop ends, so a stop never waits out the host's shutdown timeout) [PROPOSED], 4413 slow reader [PROPOSED], 4400 bad frame, 4401 auth failed or expired, 4403 revoked, 4408 hello timeout, 4426 upgrade required, 4429 rate limited.

Message types (v1 sketch): `hello`, `welcome`, `subscribe`, `unsubscribe`, `gc.message`, `gc.send`, `gc.history`, `replay.frame`, `replay.fork`, `replay.points`, `coworker.escalate` [PROPOSED, doc 31 Questions 7], `gc.read`, `gc.list`, `gc.members` [PROPOSED], `gc.react`, `gc.reactions`, `gc.reaction`, `gc.typing`, `gc.archive` and `gc.unarchive` [PROPOSED], `board.snapshot`, `board.move`, `board.assign` [PROPOSED, shape in doc 12, Assign authority and command], `board.create`, `board.card.create`, `board.edge` [PROPOSED, shapes in doc 12, Owner board commands], `board.criteria.add` and `board.criteria.list` [PROPOSED, shapes in doc 12, Acceptance contract], `memory.context` [owner-only retrieval of an agent's memory context; shapes in constellation-memory-graph.md, Retrieval operation], `resync`, `lagged`, `stream.revoked`, `presence.update`, `ui.get`, `ui.changed`, `prefs.set`, `auth.refresh`, `device.registerPush`, `ping`/`pong`.

### Settings [PROPOSED, DECISIONS-LOG round 13]
Registered in doc 03's settings registry. Operator-set, install scope. Values live in Postgres; the defaults ship in this table. Every change is audited (doc 15 `audit_log`). Settings may tighten the wire floors and never loosen them below the shipped defaults.

| Key | Type | Default | Scope (install/project/agent) | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `wire.replay_cutoff_entries` | int | 2000 | install | Operator | No; audited |
| `wire.replay_page_size` | int | 200 | install | Operator | No; audited |
| `wire.heartbeat_interval_s` | int | 20 | install | Operator | No; audited |
| `wire.heartbeat_timeout_s` | int | 60 | install | Operator | No; audited |
| `wire.reconnect_backoff_max_s` | int | 60 | install | Operator | No; audited |
| `wire.hello_timeout_s` | int | 5 | install | Operator | No; audited |
| `wire.max_sockets_per_device` | int | 5 | install | Operator | No; audited |
| `wire.outbound_queue_max` | int | 1000 | install | Operator | No; audited |
| `wire.inflight_requests_max` | int | 32 | install | Operator | No; audited |
| `wire.max_frame_kib` | int | 256 | install | Operator | No; audited |
| `wire.request_id_retention_h` | int | 24 | install | Operator | No; audited |
| `wire.push_wake_coalesce_s` | int | 30 | install | Operator | No; audited |
| `wire.typing_enabled` | bool | true | install | Operator | No; audited |
| `wire.typing_ttl_s` | int | 5 | install | Operator | No; audited (clamped 2 to 15) |
| `wire.typing_min_interval_s` | int | 2 | install | Operator | No; audited |
| `wire.compression` | bool | false | install | Operator | No; audited |
| `wire.previous_major_supported` | bool | true | install | Operator | No; audited (false sends N-1 clients `upgrade_required`) |
| `wire.allow_plaintext_overlay` | bool | false | install | Operator | Yes (owner); audited. Plaintext is loopback-only by default |
| `signin:refreshMaxBodyKib` (sign-in module, `SignInOptions`) | int | 16 | install | Operator | No (may tighten to 1 to 16, never loosen); audited. Largest `POST /auth/refresh` body; larger answers 413 before it is buffered. Implementation default |
| `wire.status_bind_address` | string | `127.0.0.1` | install | Operator | Yes (owner); audited |
| `wire.status_require_token` | bool | true | install | Operator | Yes (owner); audited. Non-loopback binds without a token are refused |

Needs counsel: none. No row changes legal exposure; the status page never carries GC, Vault or agent names.

## Behaviour and edge cases
- Ordering: per stream, in commit order (entries by `n`, versions by `ev`). None across streams.
- Dual path: GC events come from an in-process dispatcher fed by a `LISTEN` connection; presence comes from the cache provider behind one interface (doc 03). A lost NOTIFY is recovered by re-reading the log by `n` and `ev`: it delays, never drops.
- `err stale_cursor` if `after` or `editAfter` exceeds the server's latest (restored database); the client resyncs that stream.
  - Implementation (W4/W5, `Bazaar.Server/Wire/Sync`): `subscribe` answers that stream `resync` and sends the `resync` event, rather than failing the whole request. The dispatcher treats `NOTIFY` only as a prompt: each GC feed re-reads the log after its own high-water mark, so a burst coalesces into one read, and a listener reconnect marker (or the optional sweep) re-reads every active feed. A subscription registers for live events before it reads the head, buffers while it replays, and splices under a lock, de-duplicating on `ev`; a buffer overflow falls back to re-reading the log. Live delivery to a full queue sends `lagged` and drops the subscription; replay waits for room instead.
- Restore [PROPOSED, doc 33]: counters move above any value a surviving client may hold, and one `system` recovery entry is written. This is a recorded exception to gap-free sequencing (docs 01 and 04 list it).
- Sends: the response carries the assigned `n`; the echo arrives on the stream and is de-duplicated by `id`.
- Edits: clients render the current version with an "edited" marker; history is `gc.history`.
- Limits are the settings above: 5 sockets per device identity (newest wins), 1,000 queued events, request ids kept 24 h. Shared rate buckets come from doc 15.
- Security: reject plaintext credentials unless loopback, or an overlay the operator allowed (`wire.allow_plaintext_overlay`); never log payloads; `err` leaks no membership (denied and missing look the same).
- Clients never use local time for ordering.

## Testing
Real Postgres; in-process Kestrel with `ClientWebSocket`; fake clock, authenticator and push notifier. No models, no display.
- Replay: 10k messages offline, reconnect, exact set and order, no duplicates; kill the socket mid-page and resume.
- Splice: appends during replay give no gap or duplicate (property test).
- Edits: an offline edit replays once as the current version; `n` does not advance.
- Cutoff: a gap over 2,000 yields `resync`; `history` fills the hole. Restore: a cursor above the restored head gets `stale_cursor`.
- Reactions and typing [PROPOSED]: `gc.react` add, repeat and remove (one event each when it changes, none when it does not); `gc.reactions` equals the fold of the log; a non-member gets `not_found` on both and receives no `gc.reaction` or typing push; typing is rate-limited, expires and is never persisted (no `gc_event` row appears).
- Idempotency, slow consumer (`lagged`, no loss), versioning (unknown fields, no-overlap 4426).
- Auth: revocation closes within 1 s; DM denial looks like missing. Heartbeat: silent peer closed at 60 s.
- HTTP: chunked upload resumes after a dropped chunk. UI: unknown widget renders the placeholder (Avalonia.Headless). Status: shape snapshot, no chat text.

**Wire-format spike S6 [DECIDED: JSON; part 1 done, record in `docs/spikes/S6.md`].** Original plan, criteria in priority order: non-.NET consumers; toolchain cost on all heads including Android; AOT/trim safety on Android; wire debuggability; schema evolution; size and CPU. One throwaway branch, both codecs behind `IWireCodec`: implement `hello`, `subscribe`, `gc.message`, `lagged`; run the cases above; measure bytes and time for a 200-message page and a 10k replay on the owner's PC and the Android foldable; add a field and an unknown message; check Android trim/AOT warnings; record LOC and build steps. Decision rule [PROPOSED]: JSON unless a non-.NET consumer is a v1 requirement or measurements show a problem JSON cannot fix. Android items (background socket, Doze wake, network switch, overlay path) belong to doc 29.

## Work packages
1. `Bazaar.Contracts`: envelope, kinds, codes, message records (`gc.message` with `n` and `ev`), JSON source-gen context.
2. `IWireCodec` + JSON codec + golden-file tests (WP1).
3. GC sequencing: `n` and `ev` counters in append and edit transactions (doc 04; independent of WP1).
4. Connection manager: upgrade, hello/welcome, authenticator hook, heartbeats, limits (WP1, WP2).
5. Subscription engine: access, `(n, ev)` replay paging, splice, `resync`, `history` (WP3, WP4).
6. Dispatcher: `LISTEN` consumer, presence source, bounded queue, `lagged` (WP4).
7. Idempotent request layer (WP4).
8. Client transport in `Bazaar.Client.Core`: reconnect, `(n, ev)` cursor store, de-dup, ping (WP1, WP2).
9. `ui.get`, `ui.changed`, `prefs.set` with posture variants; placeholders and fallback shell with doc 27 (WP4).
10. HTTP surface: chunked blobs, search and sign-in routes, separate rate bucket (WP4; semantics in docs 01, 18, 32).
11. Status endpoint format and version reporting (independent).
12. `IPushNotifier`, wake coalescing, `device.registerPush` (WP4; doc 29).
13. Protobuf codec, spike branch only (WP2).
14. Test harness: Kestrel, Postgres fixture, fake clock (WP2).
15. [PROPOSED] `gc.react`, `gc.reactions`, `gc.reaction`, `gc.typing` and the typing `presence.update` delta (WP1, WP4; log rules in doc 01).

## Conflicts
- Bazaar.Server.md §3 transport cell: fixed with the S6 decision (DECISIONS-LOG round 15).
- Garnet on Windows: spike S2 passed (DECISIONS-LOG round 30). Its pub/sub does not guarantee order, so each `presence` delta carries the agent id and a per-agent `revision`, and the client drops stale deltas and re-fetches the snapshot after a gap (doc 23, activity and presence).
- The Android `dataSync` 6 h cap is disputed; either way no always-on socket is planned.
- Cloudflare Tunnel WebSocket fit is unverified; if an operator uses it, long sockets and heartbeats need testing.
- Doc 01 still models one `entry` table with edits as entries and numbers edits in Q1; it must follow C09 and Q1 here.
- Doc 04 must add the `ev` counter and `edit_seq` (if Q1 is accepted) and list the restore exception.
- Doc 30 says the protocol version is an integer and keeps a `dataSync` keep-alive; both must change (C40, C41).
- Resolved: doc 03 defines no `/healthz`; it owns `/health/live` and `/health/ready`.

## Questions for the owner
Answered and moved out: sequence per GC (C10), cached profile and fallback shell (C27), bare wake (C41), wake kinds (C41). Plain values and policy choices are now settings (table above).

1. Do edits take a sequence number? Recommend a separate per-GC edit counter `ev`: C09 keeps edits out of the log, and this keeps replay complete. Alternative: edits take `n`, as doc 01's question defaults. (a) separate `ev` (rec); (b) edits take `n`. This is a wire and schema shape, so it needs one answer.
2. Wire format **[ANSWERED 2026-10-25, owner: JSON; non-.NET is a fallback only, Rust]**: adopt "JSON unless a non-.NET consumer is a v1 requirement"? Recommend yes. Is a non-.NET SDK or plugin planned for v1? This is a wire-format and scope question.
3. One socket per device, with windows sharing it? Recommend yes. This changes the connection model, so it stays a question.
4. Confirm the restore policy: sequence floor plus a `system` recovery entry (PROPOSED in doc 33; FOLLOW-UP in DECISIONS-LOG). Recommend confirm. It changes gap-free sequencing, so it stays a question.

MOVED TO SETTINGS: wire.replay_cutoff_entries, wire.replay_page_size, wire.heartbeat_interval_s, wire.heartbeat_timeout_s, wire.reconnect_backoff_max_s, wire.hello_timeout_s, wire.max_sockets_per_device, wire.outbound_queue_max, wire.inflight_requests_max, wire.max_frame_kib, wire.request_id_retention_h, wire.push_wake_coalesce_s, wire.compression, wire.previous_major_supported, wire.allow_plaintext_overlay, wire.status_bind_address, wire.status_require_token (DECISIONS-LOG round 13); wire.typing_enabled, wire.typing_ttl_s, wire.typing_min_interval_s (PROPOSED, DECISIONS-LOG round 32)
