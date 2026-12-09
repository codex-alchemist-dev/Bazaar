# 95. Bazaar SDK: a thin typed client over the wire contracts

Status: PROPOSED (2026-11-30). The owner chose this shape (relayed by the coordinator, 2026-11-30): a thin typed .NET client over the wire contracts only, no authoring kit and no templates for now. Nothing else about the SDK is decided. Where a DECIDED item in doc 02 or the DECISIONS-LOG disagrees, that item wins.
Depends on: 02-wire-protocol-and-sync.md (envelope, handshake, streams, requests), 90-wire-transports-and-codecs.md (codecs and transports are optional modules), 47-licensing-and-trademarks.md (AGPL-3.0-only for the SDK), BAZAAR-COMPONENTS.md section 6 (rule 1 names `Bazaar.Sdk`).
Used by: programs outside the clients that talk to a Bazaar server (scripts, bots, test tools); the MCP server and headless CLI of doc 84 R174 would sit on it.

## 1. What it is

`Bazaar.Sdk` is one library, `Bazaar.Sdk` (module id `bazaar.sdk`). It lets a .NET program connect to a Bazaar server, authenticate, list and read GCs, post messages, subscribe to streams and receive events, using the types in `Bazaar.Contracts` and nothing else.

It does not hold server code, client UI, feature logic or a module authoring kit. It adds no wire messages: every request and event type is in `Bazaar.Contracts` (doc 02).

## 2. Boundaries

- References `Bazaar.Contracts` only. No `Bazaar.Server*`, no `Bazaar.Client.*`, no implementation project, no NuGet package. An architecture test enforces this (`SdkSurfaceTests`).
- Targets `net11.0` (current stable) and, once its SDK exists, `net12.0` (preview), per the CLAUDE.md day-zero rule (owner, 2026-11-30: .NET 10 is no longer a target). `Bazaar.Contracts` multi-targets the same set so the SDK builds against it. [PROPOSED correction, 2026-12-10; the owner chose "fix to the day-zero rule" on the decision card of 2026-12-09; the earlier text said `net10.0;net11.0`.]
- AGPL-3.0-only (owner, 2026-11-13).
- JSON over WebSocket only (doc 02, spike S6). Other transports and codecs are separate optional modules (doc 90) and plug in through `ISdkTransport` and `IWireCodec`.

## 3. Public surface

| Type | Purpose |
|---|---|
| `BazaarClient` | Connects, runs `hello`/`welcome`, matches answers to requests by id, exposes server events, answers errors as exceptions. Typed methods: `ListGcsAsync`, `SendMessageAsync`, `EditMessageAsync`, `GetHistoryAsync`, `MarkReadAsync`, `SubscribeAsync`, `SubscribeToGcAsync`, `UnsubscribeAsync`. `RequestAsync` and `SendAsync` take any registered wire payload for message types without a typed method. |
| `BazaarClientOptions` | Device id, device class (`sdk`), client build, credential, protocol version, codec, timeouts, time provider. |
| `BazaarEvent` | One event with its type, stream, sequence and time; the payload decodes on demand (`Decode<T>`, `AsGcMessage`). |
| `BazaarRequestException`, `BazaarConnectionException`, `BazaarUpgradeRequiredException` | Server error answer, closed connection (with close code), and no shared protocol version. |
| `ISdkTransport`, `ISdkConnection`, `WebSocketSdkTransport` | The seam for another transport or a fake server, and the default WebSocket transport. |
| `SdkManifest` | The module manifest (`bazaar.sdk`, no panes, commands, settings or capabilities). |

Behaviour kept deliberately small: one connection per `BazaarClient`; no reconnect, no cursor store and no replay bookkeeping (the caller keeps its cursors and subscribes again); the server's ping interval and silence limit from `welcome` are honoured; a frame that cannot be decoded ends the connection with close code 4400.

## 4. Versioning

Plain SemVer with the rest of the product (docs/VERSIONING.md). A breaking change to the public surface above is a major bump. The wire protocol major in `Bazaar.Contracts` is separate (doc 02).

## 5. Open questions

1. Should the SDK grow a reconnecting session (cursor store, resubscribe, idempotent resend), or does that stay in `Bazaar.Client.Abstractions`? Today it stays there.
2. Does a contract-test suite for third-party modules (doc 46 section 10) ship from the SDK or from the Kodo testing package? Not decided here.
3. Does the doc 84 R174 MCP server and CLI build on this client? Not decided here.
