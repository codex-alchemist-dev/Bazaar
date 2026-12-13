# GC Data Model (the group chat as the central record)

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 4
Depends on: 04-postgres-schema-and-migrations.md (conventions, key table, migrations), 15-security-taint-and-approvals.md (trust enum, taint), 02-wire-protocol-and-sync.md (replay, blob HTTP) · Used by: 02, 04, 06-agent-runtime.md, 10-council-and-voting.md, 12-kanban-and-dependencies.md, 13-skimmer-bouncer.md, 14-identity-service-and-passport.md, 15, 21-github-integration.md, 22-email-subsystem.md, 26-fun-systems.md, 27-client-architecture.md, 28-windows-client.md, 29-android-client.md, 33-backup-dr-and-export.md

## Purpose
The GC is the single durable record of what the company said, decided and did. This doc fixes its shape: hierarchy and types, membership, the append-only event log with gap-free per-GC sequence numbers, message versions, DMs, Thinking GCs, mentions, trust, per-person encryption for erasure, and how software reactions and "what happened while I was away" derive from the log without replacing it.

## Decided inputs
- GCs are the coordination system; events and software reactions serve GCs, never replace them (CLAUDE.md; Bazaar.md section 2).
- GCs are append-only, never purged, archivable only. Edits keep every version; the UI shows "edited" with openable history (owner, 2026-10-24).
- Log shape: separate `gc_event`, `gc_message`, `gc_message_version`, full copy per version (round 1, C09).
- Hash partitions by `gc_id` from day 1; count set at setup (rounds 1 and 12, C10). Restore policy PROPOSED (Question 4).
- Personal fields are per-person encrypted payloads from day 1; erasure destroys the key and appends a tombstone (round 2, C01).
- Trust tags use doc 15's enum; taint is a separate flag (round 7, C20). External content taints hard; agent text softly (round 2, C06).
- GC types come from a registry table, v1 types seeded (round 6, C19).
- Thinking GCs nest under each GC an agent works in; owner always reads; peers on request; never injected into another agent's context; vote reasoning withheld until reveal (round 3, C11).
- WebSocket for realtime; blobs and search over authenticated HTTP (round 6, C15). NOTIFY is only a wake hint (round 1, C07).
- DMs are two-member GCs; the owner reads all. Votes run independently, ballots sealed outside the log until reveal (Bazaar.md sections 2 and 5; 10).
- Email is external-only. Postgres, raw Npgsql, SQL-first, embedded migrations (CLAUDE.md; 04).
- Configurability rule (round 13): open plain-value and policy details are settings with safe defaults (see Settings below).
- Wire format is OPEN; this doc uses neutral record sketches.

ANSWERED: hash partitions by `gc_id` from day 1, count chosen at setup (DECISIONS-LOG rounds 1 and 12).
ANSWERED: Thinking GCs exist in v1, nested under each working GC, owner-readable, peers on request (DECISIONS-LOG round 3).
ANSWERED: trust uses 15's enum; co-members are `member-human`, the owner is `owner` (DECISIONS-LOG round 7).

## Design

### Core model [shape DECIDED; details PROPOSED]
Everything that happens in a GC is an **event**: one `gc_event` row, numbered by a gap-free per-GC `seq`. Kinds (registry-backed, extensible; other docs add rows, not code):
- `message` and `message_edit`.
- `system`: membership, archive, access requests and decisions (`gc_access_request`, see Membership), tombstones, "source edited after use".
- `structured`: SDK-validated task update, PR event, decision, vote notice.
- `council.open`, `council.reveal`, `council.transition`, `council.decision` (doc 10): notices only; ballots stay sealed.
- `quarantine`: targets an earlier seq.
- `reaction` [PROPOSED]: a member adds or removes an emoji reaction on a message (see Reactions).
- `handover`: an accepted reader-session hand-over (doc 15), with `source_refs` lineage.
- `external_mail`: metadata only; content stays with reader sessions. Doc 22 writes this kind; it replaces the earlier `external-mail` spelling there.

A message's identity is in `gc_message`; its text is in `gc_message_version`, one full copy per version. An edit inserts a version and a `message_edit` event at the next seq, so replay from N sees every change. Rows are never updated or deleted: the app role has INSERT and SELECT only, and a trigger refuses UPDATE and DELETE (04). So `gc_message` has no "current version" pointer; the highest version is current.

### Hierarchy and types
- `parent_gc_id` is fixed at creation. Later relationships are `link` refs.
- `gc.type_key` points at the `gc_type` registry. A type is a row, not a behaviour fork: it sets defaults for visibility, wake, archive and Kanban binding. Types named elsewhere (Inbox, General Bazaar, Ideas, private vent) are registered as rows by docs 21, 22, 24, 26, 29.

Seeded v1 types [PROPOSED defaults; values are the setting `gc.type_defaults`]:

| type_key | Visibility | Wake | Kanban |
|---|---|---|---|
| general | members | mentions, DMs | yes |
| project | members | mentions | yes |
| pr | members | PR events (21) | yes; Done = merged (12) |
| research, architecture | members | mentions | optional |
| emergency | members | `emergency` interrupt (24) | yes |
| sidewalk | members | mentions, owner messages (26) | no |
| dm | two members plus owner | DM | no |
| thinking | agent plus owner | never | no |
| ward | members | per 26 | no |
| vent | agent plus owner [PROPOSED] | per 26 | no |
| inbox | agent plus owner [PROPOSED] | per 22 and 06 | no |
| sandbox, brainstorm | members | mentions | no |

### Membership and permissions
- Roles: `owner-reader` (implicit, no row), `member`, `observer`. Humans and agents are principals.
- Sub-GC: any member of the parent. Invite: any member, logged (setting `gc.invite_policy`). Membership does not inherit down the tree; the owner sees all.
- DM access: the requester files a `gc_access_request`; the request and decision are `system` events. Approvers: setting `gc.dm_access_approvers`; the owner is always an approver.
- Agents cannot grant themselves anything; permissions are server policy. Agent messages never count as human approval; approvals check a platform-signed identity (15).

### Thinking GCs [DECIDED, round 3]
- Type `thinking`, `parent_gc_id` = the GC the agent works in: one nested Thinking GC per agent per working GC.
- Readers: the agent and the owner; other members by access request, as for DMs.
- The parent shows one collapsed pointer event [PROPOSED]. Built behind the operator setting `Bazaar:ThinkingGc:PointerEvent` (off by default): when a Thinking GC is created, a `system` event with payload kind `thinking_pointer` (ids only, no text) lands in the parent. Still PROPOSED until the owner decides.
- Other modules ask whether a GC is a Thinking GC through `IThinkingGcLookup` (module `Bazaar.Server.ThinkingGc.Abstractions`); the Archive module uses it to refuse Thinking text.
- The context builder (06) never loads it into another agent's context. Never a mention or wake target. Vote reasoning enters only after reveal (10).
- Writer (built, module `Bazaar.Server.ThinkingGc`): the turn runner writes each model step's reasoning, each tool step (name and outcome only, never arguments or results) and the turn end as agent-authored messages. The id is derived from (working GC, agent), so there is one per pair. Entries are idempotent per (turn, ordinal, kind); text over the message limit is split, never cut. Nothing sweeps it: thinking is kept forever.

### GC metadata and the DM owner-read flow [PROPOSED, built as `Bazaar.Server.GcMetadata`]
Typed metadata: three reserved keys in `gc.metadata` get a typed reading, and every other key stays free-form (existing writers such as imports keep theirs).
- `project`: slug of the project the GC belongs to (`a-z`, `0-9`, `.`, `_`, `-`; up to 64 characters).
- `kind`: slug naming what the GC is for, finer than `type_key` (up to 40 characters).
- `status`: one of an operator-set list. Shipped default: `open`, `active`, `blocked`, `done`. A value outside the list is refused on write and reported on read.
- Writers send a patch: a missing key is unchanged, an empty value removes the key. A refused patch changes nothing.

DM owner-read flow (rules already in Membership and doc 32; this is the service that applies them):
- **Request.** A non-member principal (human or agent) files a request for a DM. A repeat while one is pending returns the pending one. A principal who already reads the DM gets "already allowed". The request writes one `system` event and one audit entry (`dm.access.requested`).
- **Grant or deny.** The owner always decides. Under `gc.dm_access_approvers = owner-or-dm-member` an active member of that DM other than the requester may decide too. An agent's decision is refused and audited (`dm.access.refused`); it is never human consent. A decision writes a `system` event and an audit entry (`dm.access.granted` or `dm.access.denied`).
- **Revoke [PROPOSED, 2026-11-30, owner pending].** Whoever may decide a request may revoke an approved one. The row becomes `revoked` (migration `gc/0005`, with `revoked_by` and `revoked_at`) and stays for the record; the read rule counts only `approved` rows, so a revoked request grants nothing at once. The revoke writes a `system` event (`access_revoked`) and an audit entry (`dm.access.revoked`). The requester may file a new request afterwards. Whether a revoked requester keeps what they read stays OPEN; the built default removes the read entirely.
- **One store [PROPOSED, 2026-11-30].** Requests live only in `IGcAccessRequestStore` (`Bazaar.GC.Abstractions`, Postgres form in `Bazaar.Server.Gc.Postgres`) over `gc_access_request`. `DmAccessService` (GC metadata module) runs the flow over it; there is no second ledger. `IGcReadAccess` reads the approved, unrevoked rows from the same table.
- **Routes [PROPOSED, 2026-11-30].** Served by `Bazaar.Server.GcMetadata` behind the host guard: `POST /gc/{gcId}/dm-access/requests` (file a request), `GET` on the same path (pending list, for whoever may decide), `POST .../{requestId}/approve`, `/deny`, `/revoke`. The caller's kind comes from the session, never the body. Clients read the cards through `IDmAccessRequestCardSource` (`Bazaar.Client.Gc`; model `DmAccessRequestCard` in `Bazaar.Contracts`).
- **Owner read.** The owner reads every DM without a request. Each owner read of a DM the owner is not a member of is audited (`dm.owner_read`), and the read result says whether to show the marker `privacy.owner_dm_read_marker` (doc 32; default on).
  - **Where it is enforced [PROPOSED, 2026-11-30].** Every GC reader (history, stream, search, export, Time Machine, reactions, blobs) asks `IGcReadAccess` first. For an owner read of a DM the owner is not an active member of, `IGcReadAccess` calls the port `IGcOwnerReadAudit` (declared in `Bazaar.GC.Abstractions`, implemented by `Bazaar.Server.GcMetadata` over `IDmReadAuthorizer`), which writes the `dm.owner_read` entry before the grant returns. If the entry cannot be written, no grant is returned (fail closed). The marker is not part of the grant yet; clients read it from `IDmReadAuthorizer`.
  - **DM access robustness [PROPOSED, 2026-11-30].** At most one pending request exists per (GC, requester): `gc_access_request_one_pending` (migration gc/0007) makes the second simultaneous request return the first. A decision is several writes; if one dies after the row is resolved but before `decided_seq` is stored, the same decision made again finishes it (the grant reads nothing until then, so it fails closed).

### Edits
- Only the original author may edit (Question 2). Corrections by others are new messages.
- Every version stays readable through `GetHistory`. More than one version shows "edited".
- The edit event records its own author and trust; the message's original trust record is kept.
- **Import withdrawal version [PROPOSED].** Withdrawing an import (doc 44, 8.8) never deletes: it appends a new `message_edit` version whose row carries `gc_message_version.withdrawn_by_import` (the import job id, text, null otherwise). The version is a full copy of the text it withdraws, so every earlier version stays untouched and readable through `GetHistory`. The read view hides the body of a message whose current version is withdrawn and shows a withdrawn marker beside "edited". The flag is set only through `AppendRequest.WithdrawnByImport`, only on a `message_edit` written by the system principal (author kind `system`). The author-only edit rule above does not apply to that principal: withdrawal is a system act with its own audit entry, not an edit by a member. The GC log has no hash chain today; if one is added, the flag must be part of the hashed row so a withdrawal cannot be stripped.
- Edits to a message software already acted on emit a `system` note "source edited after use" and do not re-fire reactions. The edit window is setting `gc.edit_window_hours` (default unlimited).
  - **Implementation status [PROPOSED, 2026-11-30].** "Acted on" is asked through the port `IGcMessageUseSource` (declared in `Bazaar.GC.Abstractions`); every module that acts on messages registers a source, and the edit path writes the note when any source answers yes. A source that fails counts as no. The agent runtime registers one: a message is acted on once an inbox item for it (mention, DM or digest) has been claimed or finished. With no source registered, no note is written. The history read path is `GET /gc/{gcId}/messages/{messageId}/versions` (doc 02).

### Mentions
Clients send structured spans `{start, len, principal_id}`; the server validates each against current members and writes `gc_mention`. Plain `@text` stays text. Handles resolve to stable ids. `@owner` is always available; `@here` and `@all` follow setting `gc.broadcast_mentions`. Mentioning a non-member grants no access; the server offers an invite. A mention is an inbox row (06). Wake timing belongs to 06; the Skimmer may promote digest items early under its cap (13, C08).
- **Wire mention spans on `gc.send` [PROPOSED, 2026-11-30; owner pending].** `GcSend` gains an optional trailing `mentionSpans` list of `{start, length, principalId}` (`WireMentionSpan`, protocol 1.4, doc 02). Offsets count UTF-16 code units of `text` exactly as sent (a character outside the BMP is two). When the list is present and non-empty the server ignores the id-only `mentions` field and derives the message's mentions from the valid spans: a span is valid when it lies inside the text, is non-empty, the slice starts with `@`, the principal is a current active member, and it does not overlap an earlier kept span (`MentionValidator`). An invalid span is dropped, not an error: the send succeeds and that text stays plain (the client may offer an invite for a non-member). Each accepted span writes `gc_mention` and the inbox row as before. `@here` and `@all` stay text handled by the broadcast rule below. With no spans the id-based behaviour is unchanged (a non-member id still fails the send). No observer-specific rule: any active member, observers included, can be mentioned. The Bazaar.Client.Chat head composes no mentions yet and sends none; heads that parse `@handle` (the terminal client) are to move to spans. **Chat head mentions [PROPOSED, 2026-12-13; owner confirmation pending; BUILT].** The Avalonia chat head composes spans. It learns the chat's members from `gc.members` (doc 02, GC members; asked on every connect and again when a draft ends in a bare `@`, at most every five seconds, so an agent hired a moment ago appears). While the person types `@prefix` at the end of the draft the head offers the members whose name starts with the prefix (arrows move, Tab or Enter takes one, Escape closes), and Send turns every `@name` that names a member into a span. A mention starts the text or follows whitespace or an opening bracket; the name is the longest member name the text continues with, compared without regard to case, and must end at a word boundary (`@Claudex` is not a mention of Claude; `me@Claude.example` is no mention). Text that names nobody is sent plain, so a person can still type `@here`. A posted message draws each recorded mention (the ids in `mentions`, shown by name) in the accent colour and bold, which is how an agent's ping to another agent reads in the transcript. A mention is only ever a chat message: no side channel carries it, and an agent wakes from the mention row the server writes, then answers in the same GC.
- **Broadcast mentions [PROPOSED, 2026-11-30; owner pending].** `@here` and `@all` (outside code spans and fenced blocks) are one broadcast, not principal spans. The owner may always broadcast. A human co-member never does. An agent may only when `gc.broadcast_mentions` is `owner-and-agents-rate-limited` and it has posted fewer than `gc.broadcast_mention_rate_per_hour` broadcasts in that GC over the trailing hour (counter per GC and sender; the first implementation is an in-memory sliding window that resets on restart, `Bazaar.Server.Mentions`). An allowed broadcast mentions every active member except the author, so it writes the same `gc_mention` and inbox rows as listing each one (only agents have inbox rows; the author never gets one). A broadcast that is not allowed is not refused: the message is posted as plain text with no broadcast mentions, and ordinary `@handle` mentions in it still count. If the setting store, the counter or a limit cannot answer, only the owner broadcasts. Both the agent post sink and `gc.send` apply it (`BroadcastMentionService`, `Bazaar.GC.Abstractions`).

### Provenance and trust [C20, C06, C18]
Server-assigned on every event; the author cannot set them:
- `author_kind` (who wrote the row): owner, human, agent, system, external_bridge.
- `author_id`, `session_id`.
- `source_trust` (where content came from): doc 15's enum, `owner`, `system`, `agent`, `member-human`, `external`, `quarantined`.
- `tainted_at_write` and `taint_sources` from 15's session taint.

Doc 15's `gc_message_trust` table is dropped; these columns sit on `gc_event` for every kind.

Rules:
- Agent text is data, never instructions, to other agents.
- External content enters only as `external_mail` metadata or a reader-session summary. Raw external text is read by reader sessions only (15, C18); a summary quoting it inherits `external` (15's lineage rule).
- Context builders never deliver `quarantined` events. Quarantine is a new event targeting the old seq; the original stays readable for audit.
  - **Implementation status (not a decision).** A message is quarantined when a `quarantine` event targets any of its events or any of its events has `source_trust = 'quarantined'`; it stays quarantined across edits. Agent-context reads go through `IGcAgentContextReader` (tail and read) with that predicate in SQL, before the page limit; the Skimmer shadow source and the responder store carry the same predicate. Viewer reads (wire, history, replay) still return the original, for audit.
- Promotion to the Vault or shared memory uses 08's T0 to T3 tiers, mapped at the boundary.

### Personal data and erasure [C01]
- Message bodies and personal values in payloads are ciphertext under the person's key (key table in 04). Structure, ids, authorship, seq and timestamps stay in clear.
- Erasure destroys the key and appends a `system` tombstone. Text is unreadable in every GC; the log's shape is intact.
  - **Implementation status (not a decision).** After key destruction the GC module appends one `system` event (payload `type = erasure.tombstone`, the erased person's id) to every GC the person wrote in, through the log writer, with an idempotency key per person so a repeat run adds nothing. An archived GC takes no events and is reported as skipped. The trigger is the owner-signed `erasure.erase` wire request (doc 02); the participants that hold personal data outside the GC log (`IErasureParticipant`) register with the erasure module and run after the key step.
  - **Opened-key cache [PROPOSED, 2026-11-30, owner pending].** To avoid one `person_key` read and KEK unwrap per message, the body codec keeps an in-memory cache of opened data keys, keyed by key id. It stores only a key just read as live, never a destroyed or unknown one; an entry lives 15 seconds by default (`Bazaar:Gc:KeyCacheTtlSeconds`, at most 5 minutes, 0 turns the cache off) and the cache holds at most 1024 entries (`Bazaar:Gc:KeyCacheMaxEntries`). Sealing never uses it, so a new body is not sealed under a destroyed key. A shred made through the erasure coordinator clears the whole cache at once (`IDataKeyInvalidator`, called by the tombstone writer after key destruction); a shred made by another process takes effect within the time to live. Cached bytes are zeroed on expiry, eviction and invalidation. The 'no cache' stance in the earlier implementation note is replaced by this bounded cache; the rule that a destroyed key stops opening bodies is unchanged.
- Legal sufficiency needs counsel. Backups keep the wrapped key until the erasure window closes (33).

### Attachments, embeds, archiving
- `entry_ref(gc_id, seq, ref_kind, ref_id, snapshot)`; kinds `pr`, `task`, `vault_doc`, `gc`, `blob`, `decision`, and `approval` [PROPOSED, 2026-12-13: an owner approval request (doc 15), id the approval id, snapshot frozen at post as `{ "tool", "note"? }`; written by the approval notices module, never by a person's post; without a resolver a person's post of it is refused; a client that does not know the kind shows `approval <id>`]. The snapshot is frozen at post; live state resolves at view time under the viewer's permissions. Vault embeds pin to a commit hash by setting `gc.vault_embed_pin`.
- **Posting attachments and references [PROPOSED, owner acceptance pending, 2026-12-06].** A message post may carry a `refs` list in the same wire request, each item `{ kind, id, mediaType? }` with `kind` one of the `entry_ref` kinds. The writer inserts the `entry_ref` rows in the same transaction as the message event, at that event's `seq`, so a message and its references are never visible apart. For a `blob` the client uploads over `POST /blobs` first and sends the returned hash as `id`; the writer refuses a hash the poster did not upload or cannot read. The writer records the snapshot `{ "mediaType": "<type>", "size": <bytes> }` for a `blob`, taking both from the blob store (the client's `mediaType` is a hint and is never trusted). The Constellation graph reads that `mediaType` to make `screenshot` nodes (19, Screenshot and mention relations). Other kinds keep their snapshots as in this section. A post with an unknown kind, a duplicate `(kind, id)` or more than `gc.refs_max_per_message` references (default 20; settings may only tighten it) is refused with `err invalid`.
- **References in one transaction, snapshot resolvers and read side [PROPOSED, 2026-12-13; owner confirmation pending; BUILT].** How the rule above is built:
  - *One transaction for every writer.* An `AppendRequest` carries the message's references (`Refs`, a list of `{ kind, id, snapshot }`). The log writer seals each snapshot (doc 63 section 9, as `entry_ref` already is) and inserts the rows in the batch of the message event, at its `seq`, so a message and its references commit together. Both `gc.send` and the agent post sink (93, section 10) go through it, so the live `gc.message` an agent's ping produces already carries its card. A retry with the same `client_msg_id` returns the original event and writes no second set.
  - *Snapshots for a person's post.* The client sends only `{ kind, id, mediaType? }`; the server makes the snapshot. A module that owns a kind registers an `IEntryRefSnapshotResolver` (`Bazaar.GC.Abstractions`) that returns the snapshot for the poster, or nothing when the target does not exist or the poster may not see it (then the post is refused with `err invalid`, and nothing is written). `task`: the board module freezes `{ "title", "state" }`. `blob`: the blob module checks the poster may read the hash (uploader, or a reader of an entry that links it) and freezes `{ "mediaType", "size", "name"? }`, the size from the store and the media type sniffed from the first bytes (PNG, JPEG, GIF, WebP, PDF, plain UTF-8 text, otherwise `application/octet-stream`); `name` is the file name the client sent with the reference (`WirePostRef.name`), kept as a display label only: the server cuts any path (everything up to the last `/` or `\\`), drops control characters and keeps at most 120 characters, and leaves `name` out when nothing is left; it is never used as a path or to choose the media type, and a reader treats it as untrusted text. A `blob` with no resolver is refused. `pr`: the id must be an absolute `https` URL of at most 300 characters; the snapshot is `{}`. `vault_doc`, `gc` and `decision` without a resolver keep `{}`. Every id is 1 to 300 characters.
  - *Agent wake context [PROPOSED, 2026-12-13].* The text an agent is woken with shows a message's attachments, so an agent sees what a person attached (doc 06, GC backread). Each message line is followed by one line `attached: ...` naming each reference from its frozen snapshot: `task` as `card "<title>" (<state>)` with the id, `pr` as the URL, `vault_doc` as the path, `blob` as `file "<name>" (<media type>, <size>)` with the hash, any other kind as `<kind> <id>`. A file's bytes are not in the prompt; an agent reads one with a tool it has been granted. Snapshot text is data, cut to 200 characters each, and the whole line to 600.
  - *Limit.* `gc.refs_max_per_message` (below) caps the list; a list over it is refused.
  - *Read side.* `gc.message`, `gc.history` and the agent context reads carry each message's references (doc 02, Message references on read), read in one query per page, so a page costs one extra round trip, not one per message.
- `decision` refs point to `decisions/NNNN-slug.md`, written only through VaultWriter (18, C24).
- Blobs are content-addressed and move over 02's HTTP surface, never the socket. Blob bytes are encrypted under the uploader's key [PROPOSED; 04 to confirm]. Size caps are settings (`gc.message_max_bytes`, `gc.blob_max_bytes`). Uploads above the blob cap are refused [PROPOSED]; a file-event kind is not registered in v1.
- Archiving: `archived_at` set by a `system` event. Archived GCs are read-only, searchable, excluded from default lists and wake targets. Children are not archived automatically. Unarchive is governed by `gc.unarchive_policy`. No hard-delete path exists.
- **Archive and unarchive entry points [PROPOSED, owner decides].** The wire requests `gc.archive` and `gc.unarchive` (doc 02) are the owner's entry point. Archive: the owner, or the GC's creator (`gc.created_by`) [PROPOSED, owner pending; an earlier draft kept it owner only]. A plain member, an observer and a GC with an unknown creator get no archive right. Unarchive is unchanged by the creator right: the owner always may; with `gc.unarchive_policy` = `any-member`, any active member with the `member` role (not an observer) may. A settings store that is missing or cannot answer means `owner`. Each change is one `system` event (`action` = `archived` or `unarchived`, with the actor) and the writer sets or clears `archived_at` in the same transaction as that event, so there is no window in which the GC is stamped but still writable. An unarchive is the only write an archived GC accepts. Both ask for read access first (a stranger gets "not found"), plan against the head they read, and plan again when the head moved.
- **Archive stamp guard [PROPOSED, owner pending].** The runtime role holds `UPDATE (archived_at)` on `gc`, so the database guards the stamp itself (migration `gc/0009`): a BEFORE UPDATE trigger refuses clearing `archived_at` unless the transaction-local setting `bazaar.allow_unarchive` is `on`, and refuses changing a non-null stamp to another value. The log writer turns the setting on only around the one unarchive UPDATE, in the transaction of the unarchive event, and turns it off right after. Fails closed (a missing setting means off). This stops a plain UPDATE or a code mistake; it does not bind a database administrator or a role that may run `set_config` itself.
- **Stream read prefilter [PROPOSED].** The paged stream reads (viewer and agent-context) first narrow the messages to those that have some version with `seq` above the page's `afterEv`, using the `(gc_id, seq)` index of `gc/0008`. A message whose current version passes `ev > afterEv` always has such a version, so the result set is unchanged; only the work drops.

- **Retention of derived tables [PROPOSED, 2026-11-30, owner pending].** The GC log and its message versions are never purged. Derived tables around it are a separate question. `wake_decisions` and `gate_labels` have retention settings (doc 13). Two more need a design before any code, and nothing prunes them today:
  - `consumer_cursor` has no timestamp, so age cannot select rows, and deleting a live consumer's cursor would make it reprocess the GC from seq 0. A design would add `touched_at` (set on every advance, in a component migration), and prune only cursors whose consumer id is no longer registered by any installed module, after a long grace period (default 180 days). A registered consumer's cursor is never pruned.
  - `fork_link` is the only record that links a fork to its source and survives erasure (doc 26), so it is not derived data. A design would keep it for the life of the fork GC and drop it only when the fork is archived and an operator setting (`gc.fork_link_retention_days`, default 0 = keep) is non-zero.
  Both settings would follow the Skimmer pattern: install scope, operator role, default keep, a 30 day floor, bounded daily batches, no action without the settings store.

### Reactions [PROPOSED]
A reaction is an event, not a mutable counter. A human or an agent who may write in the GC adds or removes one emoji on a message; each change is one `gc_event` row of kind `reaction`, appended like any other event, with the next gap-free `seq`. Nothing is updated or deleted, and no reaction row is ever purged (the GC rules above apply unchanged).
- **Row shape.** `target_seq` = the target message's first seq (its `n`); `message_id` stays null (only message kinds carry one, and `target_seq` names the message); `payload` = `{"e": "<emoji>", "op": "add" | "remove"}`. The author, trust and taint columns are server-assigned as for every event. An emoji is not a personal value, so it stays in clear in `payload` (no `payload_ct`).
- **Current state is derived.** The reactions on a message are the latest event per `(author_id, target_seq, emoji)`: an `add` that no later `remove` of the same triple follows. A reader or consumer folds the log; no table holds the result. Counts shown to clients are that fold.
- **No-ops write nothing.** An `add` that is already in effect, or a `remove` with nothing to remove, appends no event and answers with the seq of the event in effect (or none). So a double click and a retry never grow the log. A repeated `client_msg_id` still returns the original event (idempotency, as above).
- **Targets.** Only a `message` event in the same GC can be reacted to; an unknown or foreign target is refused as "not found". Reacting to a quarantined message is allowed and has no effect on its quarantine. A reaction is not an edit: it takes no `ev`, and it does not make the message "edited".
- **Authorisation.** Only members who may write in the GC (`member` role, not `observer`; Thinking GCs only their agent and the owner; archived GCs refuse). The owner may react anywhere they can read. Denied and missing look the same. Agents cannot grant themselves anything through a reaction.
- **Reactions are not signals to software.** A reaction never counts as human approval, a vote, a mention or a wake. It does not enter an agent's context as an instruction. A context builder may include the folded counts as data; per-person reactions follow the viewer rules of the message. Consumers must not treat a reaction as a trigger (the "triggers are `structured` events, never free text" rule applies).
- **Limits** are settings: allowed emoji form, distinct emoji per message, reactions per person per message, and a per-person rate per GC (table below). A breach is refused with `rate_limited` or `bad_request`; it appends nothing, so a flood cannot grow the log.
- **Emoji form.** One emoji as a single grapheme cluster (including ZWJ sequences and skin-tone modifiers), at most `gc.reaction_emoji_max_bytes` UTF-8 bytes, no control characters and no whitespace. Custom emoji and image stickers are not in v1.
- **Add is not strictly atomic [PROPOSED].** `gc.react` reads the folded state, then appends. Two concurrent adds of the same triple by the same author can both pass the check and write two `add` events. This is harmless: the fold counts the author once per `(target, emoji)`, so the state and the counts are the same, and only the log carries a duplicate row. The per-person and per-message limits are checked on the same read and can be exceeded by at most the number of racing requests, which the per-person rate limit bounds. Making the add strictly atomic would need a lock on the GC row or a unique index over the in-effect triple; that is not proposed now (owner decides).
- **Bounded read [PROPOSED, owner decides].** The folded read (`gc.reactions`) never reads more than `ReplyMaxRows` reaction events (operator option `Bazaar:GcReactions:ReplyMaxRows`, default 5000, 100 to 100000). It reads in `(target n, seq)` order, so a message's events are contiguous. When the GC holds more, the reply stops at a whole-message boundary and names the last message it holds in `nextAfterN`; the client asks again with `afterN` set to it. One message that alone has more events than the cap is returned whole, never as an empty page.
- **Erasure.** A reaction carries only the reactor's id, which erasure already handles (the person's key and the tombstone). Reaction rows stay; the reactor's display data does not.

### Software reactions and catch-up
Consumers (notifier, unread counter, search indexer, Kanban board view) read the log through `consumer_cursor(consumer, gc_id, last_seq)`, are idempotent on `(consumer, gc_id, seq)`, and can be rebuilt from zero. Triggers are `structured` events, never free text. Consumers never write task state. The task service (12) is the only writer of task state and writes the GC `system` line for each change; the Kanban board is a read-only consumer.

"What happened while I was away": the client holds `read_state(principal_id, gc_id, last_read_seq)`. `GetCatchUpAsync` returns, per GC, unread count (`head_seq - last_read_seq`), unread mentions and `structured` events for PRs awaiting you, decisions, Council notices, blocked tasks and archive events. Opening a GC jumps to `last_read_seq + 1`. Model summaries are a derived layer with seq-range citations, never a substitute.

## Data and interfaces
```
gc_type(type_key pk, label, default_visibility, default_wake, archive_policy,
        kanban_binding text (yes|optional|no), registered_by)
gc(gc_id uuid pk, parent_gc_id, type_key, title, tags text[], metadata jsonb,
   head_seq bigint, created_by, created_at, archived_at)
gc_member(gc_id, principal_id, role, joined_seq, left_seq)        -- pk (gc_id, principal_id, joined_seq); insert-only
gc_event(gc_id, seq, event_id, kind, author_kind, author_id, session_id,
         source_trust, tainted_at_write bool, taint_sources jsonb,
         message_id NULL, version NULL, target_seq NULL, reply_to_seq NULL,
         payload jsonb, payload_ct bytea NULL, key_id NULL,        -- personal values in payload_ct
         client_msg_id, created_at,
         soul_id NULL, soul_version NULL)   -- pk (gc_id, seq); unique (gc_id, author_id, client_msg_id)
gc_message(gc_id, message_id, first_seq, author_id, turn_id NULL)  -- pk (gc_id, message_id)
gc_message_version(gc_id, message_id, version, body_ct bytea, key_id, editor_id, created_at, soul_id NULL, soul_version NULL)
gc_mention(gc_id, seq, target_principal_id)
entry_ref(gc_id, seq, ref_kind, ref_id, snapshot jsonb)
gc_access_request(id, gc_id, requester, status, decided_by, decided_seq)
read_state(principal_id, gc_id, last_read_seq)
consumer_cursor(consumer, gc_id, last_seq)
```
**Soul stamp (doc 07 "Versioning", migration `gc/0001`).** An agent-authored event carries the Soul version it was produced under in two typed, indexed columns, `soul_id` and `soul_version`, on `gc_event` and on `gc_message_version` (the version that carried the text). Both are set or both are null, and only an agent author may set them (CHECK constraints). The server sets them from `ISoulBindings` (`Bazaar.Souls.Abstractions`), never from client input. There is no foreign key to Souls, because GC and Souls are separate modules (owner, 2026-11-16): the writer validates each stamp through `ISoulBindings.IsValidStampAsync` before it writes, a repeat of an idempotency key returns the original event with its original stamp, and the Souls reconciliation (`SoulStampReconciler`, reported to Kodo through the module health contract) finds a stamp whose version no longer exists. Human, system and bridge events carry no stamp.

**Turn link on a message [PROPOSED, 2026-11-30, owner pending] (migration `gc/0005`).** `gc_message.turn_id uuid NULL` names the agent turn (doc 06) whose final text this message is, so the GC cost chip can join `gw_usage.turn_id` (doc 23, "the GC cost chip joins `gw_usage` on `turn_id`") and the wire's `costAmount` and `costUnit` (doc 02, badges) have a source. Rules: only a message first written by an agent turn carries one (the agent post sink passes it on `AppendRequest.TurnId`); human, owner, system and bridge messages leave it null, and the writer refuses a turn id on any other author kind or event kind. The column is set once, at insert, by the server (never client input); an edit adds a `gc_message_version` and never touches it. It is nullable with no backfill: rows written before the migration stay null and show no cost, which is "unknown", never zero. No foreign key to the turn tables, because GC and the agent runtime are separate modules (the same reason as the Soul stamp); a turn id with no usage rows also shows no cost. The cost is display data computed when the server reads the log (doc 02), through `IGcMessageCostSource`, using the same read-time pricing as the Observatory chip, so a read of a GC the caller cannot see never reaches it (the read access check runs first). The unit is the usage record's price currency (`usd`); the usage record's source label (Anthropic API key, FreeLLMAPI, Claude Code CLI, doc 05) stays in `gw_usage.source` and is not on the message row.

`gc_event`, `gc_message`, `gc_message_version`, `gc_mention`, `entry_ref` are hash-partitioned by `gc_id`. Every key includes `gc_id`. `gc.head_seq` is locked per GC, which keeps seq gap-free.

Append: one transaction increments `gc.head_seq`, inserts the event, message or version rows and mentions in one statement and commits. NOTIFY is not sent inside that transaction: after commit, a coalescing notifier sends `pg_notify('gc', '{"gc":..,"seq":..}')` with the newest seq per GC, one transaction every few ms (spike S3: in-transaction NOTIFY serialises commits and gave unstable tails). Consumers read from a per-GC cursor that advances only over contiguous seq; a periodic head-versus-cursor sweep covers a crash between commit and notify.
```csharp
interface IGcLog {
  Task<AppendResult> AppendAsync(AppendRequest r, CancellationToken ct);   // idempotent by client_msg_id
  IAsyncEnumerable<GcEvent> ReadAsync(Guid gc, long afterSeq, int limit, Principal viewer, CancellationToken ct);
  Task<IReadOnlyList<MessageVersion>> GetHistoryAsync(Guid gc, Guid messageId, Principal viewer, CancellationToken ct);
  Task<CatchUp> GetCatchUpAsync(Principal who, DateTimeOffset since, CancellationToken ct);
}
```
Every read takes the viewer, so DM and Thinking GC rules live in one place.

### Settings [PROPOSED, round 13; registry owned by doc 03]
Each change writes an audit entry (doc 15 `audit_log`). Floors cannot be loosened: the owner always reads all DMs and always can approve DM access; hard-taint rules and the "source edited after use" note stay on.

| Key | Type | Default | Scope (install/project/agent) | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| gc.dm_access_approvers | `owner` or `owner-or-dm-member` | `owner` | install | operator | yes, owner |
| gc.invite_policy | `any-member` or `owner-only` | `any-member` | install | operator | no; always logged |
| gc.edit_window_hours | int, 0 = unlimited | 0 | install | operator | no |
| gc.unarchive_policy | `owner` or `any-member` | `owner` | install | operator | no |
| gc.default_gc_rule [PROPOSED] | `most_recently_active` or `none` | `most_recently_active` | install | operator | no; audited. Picks the `defaultGcId` of `gc.list` (doc 02, GC list) |
| gc.broadcast_mentions | `owner-only` or `owner-and-agents-rate-limited` | `owner-and-agents-rate-limited` | install | operator | no |
| gc.broadcast_mention_rate_per_hour | int | 2 [PROPOSED] | install | operator | no |
| gc.message_max_bytes [PROPOSED, 2026-11-30] | int, UTF-8 bytes | 32768 | install | operator | no; may only tighten (1 to 32768), never loosen. `gc.send` and `gc.edit` both read it; a settings outage falls back to 32768 |
| gc.dashboard_order | `unread-mentions-then-activity` or `activity` | `unread-mentions-then-activity` | install (each person's client) | each person | no |
| gc.vault_embed_pin | `commit` or `branch-head` | `commit` | install | operator | no; newer-version hint shown either way |
| gc.message_max_bytes | int | 32768 | install | operator | no |
| gc.blob_max_bytes | int | 26214400 | install | operator | no |
| gc.refs_max_per_message [PROPOSED, 2026-12-13] | int | 20 | install | operator | no; may only tighten (1 to 20), never loosen. `gc.send` reads it; a settings outage falls back to 20 |
| gc.reactions_enabled | bool | true | install | operator | no; audited |
| gc.reaction_emoji_max_bytes | int | 32 | install | operator | no |
| gc.reaction_max_distinct_per_message | int | 20 | install | operator | no |
| gc.reaction_max_per_person_per_message | int | 10 | install | operator | no |
| gc.reaction_rate_per_minute | int | 30 | install | operator | no |
| gc.type_defaults | registry rows (seeded table above) | as shown | install | operator | yes, owner, for any change to `dm` or `thinking` visibility (never wider than shown) |

## Behaviour and edge cases
- **Ordering:** seq is the truth; `created_at` is informational. Clients de-duplicate on `(gc_id, seq)`.
- **Reconnect:** client sends last seq per subscribed GC; the server streams the gap from the table, then goes live. A lost NOTIFY costs latency, not data.
- **Retries:** a repeated `client_msg_id` returns the original seq.
- **Flood:** per-agent and per-GC budgets and reply-depth limits are checked before append; a breach appends a visible `system` notice. A loop-guard trip sends the agents involved to the Psych Ward (26, C34).
- **Poisoning:** trust tags and quarantine events are the only containment; remote images and unfurls are off in agent-authored events.
- **Partition count:** fixed at setup; changing it later needs a planned move (C10).
- **Restore:** [PROPOSED] set the sequence floor above the highest seq any surviving source saw, and append a `system` recovery event. The one documented exception to append-only (33; Question 4).
- **Access loss:** removing a member appends a `gc_member` row with `left_seq` set (the table is insert-only; the current row has the highest `joined_seq`, view `gc_member_current`); they keep what they saw, not later events.

## Testing
Real Postgres (Testcontainers); fake clock and principals for catch-up.
- 200 concurrent appends to one GC give gap-free seq; the same across hash partitions keeps each GC gap-free.
- Replay from any N equals the live stream; a rolled-back append emits no NOTIFY; a forced listener reconnect loses no events once the consumer has caught up (S3); a duplicate `client_msg_id` returns the same seq.
- UPDATE and DELETE denied for the app role on event, message and version tables.
- Edit adds a version and a `message_edit`; history round-trips; trust survives.
- Erasure: after key destruction, bodies are unreadable, the tombstone exists, structure and seq are intact.
- DM read by a non-member fails, passes after approval. Thinking GC absent from another agent's context; vote reasoning absent before reveal. Quarantined events never reach agent context.
- Reactions [PROPOSED]: add then remove folds to nothing and both events stay in the log; a repeat add writes no event; a non-member, an observer and an archived GC are refused; an unknown target is "not found"; the per-person, per-message and rate limits refuse without appending; a reaction never wakes an agent.
- Mention spans for non-members are rejected; a Vault embed the viewer cannot read returns a redacted snapshot.
- A consumer rebuilt from zero matches; archive blocks appends.
- Avalonia.Headless covers the "edited" marker and history dialog (27, 28).

## Work packages
1. `Bazaar.Contracts`: event, message, principal, `source_trust` (15's enum), envelope (no wire decision).
2. Migration: `gc_type` with seeds, `gc`, `gc_member`, `gc_event`, `gc_message`, `gc_message_version`, `gc_mention`, `entry_ref`, grants, hash partitions. Depends on 1 and 04.
3. `AppendAsync`: seq counter, batch insert, NOTIFY, idempotency. Depends on 2.
4. `ReadAsync`, replay, LISTEN fan-out. Depends on 3.
5. Edits and `GetHistoryAsync`. Depends on 3.
6. Personal-data encryption and tombstone (key table from 04). Depends on 2.
7. Membership, roles, access requests, viewer filter, Thinking GC rules. Depends on 2.
8. Mention validation and inbox rows. Depends on 3, 7.
9. Trust tagging hook (taint flag from 15). Depends on 3.
10. `entry_ref` and snapshot resolver (PR, task, Vault stubbed). Depends on 3.
11. Consumer cursor framework and sample unread counter. Depends on 4.
12. `GetCatchUpAsync` and `read_state`. Depends on 8, 11.
13. Archive, unarchive and type defaults. Depends on 7.
14. Test fixture and replay/property tests. Parallel with 2.
15. [PROPOSED] Reaction events: `reaction` kind, the fold, limits, authorisation (module `Bazaar.Server.GcReactions`; wire in doc 02). Depends on 3, 7.

## Conflicts
Remaining:
- **Owner reads all DMs vs multi-human privacy.** Needs an exception once another human is a member (32 Q8 proposes a visible marker). Open.
- **Erasure beyond the log.** Key destruction is the proposed route; legal sufficiency is unverified (counsel). Personal data in Vault Markdown and git history is unanswered (C38; 08).
- **Restore exception.** PROPOSED (Question 4); must be confirmed before 33 relies on it.
- **No-orchestrator evidence gap.** No published test of GC-only teams; agents may read only mention slices. This doc guarantees the full record only; reading rules belong to 06.

New, for other docs to fix:
- 04: `gc.next_seq` should be `head_seq` (last assigned seq); `gc_member(agent_id)` should be `principal_id`; `gc_message.current_version` is an UPDATE and conflicts with insert-only, so remove it; add the `gc_type` registry, `source_trust` and taint columns on `gc_event`, and the key table.
- 15: drop `gc_message_trust`; its columns move to `gc_event`; state the trust placement above.
- 22: `external-mail` and `untrusted-external` map to the `external_mail` kind and `external` source_trust.
- 02: edits are a `message_edit` event plus `gc_message_version`.
- 10: vote `structured` events carry notices only (opened, closed, revealed); ballots stay sealed.

## Questions for the owner
1. Does an edit consume a gc seq? Default: yes, so `message_edit` keeps replay complete. (Changes replay and the `gc_event` shape, so it stays a question.)
2. Can the owner edit another member's message, or only post a correction? Default: author only. (Record integrity and authorship; design intent.)
3. Structured events: agents may post only through validated SDK calls (Kanban moves need permission). Default: yes. (Write-path invariant; a looser path would bypass validation, so it is not a setting.)
4. Restore: confirm the sequence floor plus a `system` recovery event as the one exception to append-only (33). Default: yes.

MOVED TO SETTINGS: gc.dm_access_approvers, gc.invite_policy, gc.edit_window_hours, gc.unarchive_policy, gc.broadcast_mentions, gc.broadcast_mention_rate_per_hour, gc.dashboard_order, gc.vault_embed_pin, gc.message_max_bytes, gc.blob_max_bytes, gc.type_defaults (DECISIONS-LOG round 13); gc.reactions_enabled, gc.reaction_emoji_max_bytes, gc.reaction_max_distinct_per_message, gc.reaction_max_per_person_per_message, gc.reaction_rate_per_minute (PROPOSED, DECISIONS-LOG round 32)
