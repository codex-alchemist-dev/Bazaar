# 94. Notifications channel registry: one contract for outbound notices

Status: PROPOSED (2026-11-29). Design intent for the extraction of the Notifications library (convergence section 4, item 5; doc 85 R-42). Nothing here is DECIDED. `Bazaar.Server.Notifications` (+ `.Fcm`, `.UnifiedPush`, `.Postgres`) is built; `Bazaar.Client.Push.Fcm` is built but not loaded by the Android head. Where a DECIDED item in doc 22, doc 02 or the DECISIONS-LOG disagrees, that item wins.
Depends on: 22-email-subsystem.md (mail back ends, taint, tiers), 02-wire-protocol-and-sync.md (content-free wake, fetch over the authenticated connection), 85-extraction-portability.md (portability rules P-01 to P-08, readiness checklist 3b), BAZAAR-COMPONENTS.md (`Principal`, `Scope`).
Used by: the Notifications extraction (target repo `Module.Notifications`); Bazaar's push and mail modules, which consume it.

## Purpose

Bazaar sends outbound notices through three channels: a content-free push wake to a device (doc 02, doc 29), email to an external address (doc 22), and approval cards in the client (doc 22 tiers, doc 15). Each has its own code today. This doc proposes one channel registry that the three share, so a consumer can register channels, send a notice through one of them, and get a receipt, without knowing which transport is behind it.

## Scope of the extraction

Only channel-neutral contracts and pure logic move to `Module.Notifications`. Providers are separate provider modules: `Push.Module.Fcm` and `Push.Module.UnifiedPush` (round 39 of DECISIONS-LOG supersedes convergence section 4a and rule P-08). ntfy is not a third provider: it is the self-hosted distributor behind UnifiedPush (`docs/deep-dives/Bazaar.Android.md`, DECIDED).

| Part | Goes to `Module.Notifications` | Stays in Bazaar |
|---|---|---|
| Channel identity and kind | `ChannelId`, `ChannelKind` (open string token, not an enum of Bazaar kinds) | Bazaar's channel list and settings |
| Registry | `INotificationChannelRegistry`: register, resolve, list health | Setup that picks which channels exist |
| Delivery request and receipt | `NotificationRequest` (key, channel, recipient token, body kind), `DeliveryReceipt` (key, channel message id, already-sent flag) | Mail addresses (`MailboxRef`), SMTP and IMAP, HTTPS senders |
| Idempotency | Same-key rule: a repeated key returns the first receipt and sends nothing (matches `SendReceipt` in doc 22) | Persistence of receipts |
| Content-free wake | `IWakeChannel` contract: a wake carries a kind token only, never text, ids or cursors (doc 02) | `IWakeFetcher`, `ILocalNotifier`, the Android handler, the device push-provider selection |
| Approval card | `IApprovalCardChannel` contract: a card carries a title, a body reference and an options list; the decision returns to the caller | Owner-decision cards, tier rules (doc 15), the client screen |
| Mail | Nothing. Mail is one consumer's channel. | `IMailBackend`, `MailboxRef`, `RawMail`, `OutboundMail`, back ends, screening (doc 22) |

## Rules

- P-01: no Bazaar, GC, agent, company or project vocabulary in public types. The wake kind is an open token; Bazaar's values (mention, direct message, owner decision, quota) are defined in Bazaar.
- P-02: settings and keys use the `cdax.notifications.*` prefix.
- P-03: no third-party packages. .NET base library and `Cdax.Core` contracts only.
- P-04: `AddCdaxNotifications(...)` adapter in a separate `Cdax.Notifications.DependencyInjection` project. The core works without it.
- P-05: SemVer, own repo and CI, .NET 11 only.
- P-06: a sample consumer in the tests that references only the package surface.
- P-07: tests use in-memory fakes only. No Postgres, network or clock beyond injected `TimeProvider`.
- P-08: providers are separate provider modules (DECISIONS-LOG round 39, supersedes the earlier "stay in Bazaar") and are listed in the library readme. The device-side push providers are `Bazaar.Client.Push.Fcm` and `Bazaar.Client.Push.UnifiedPush` (`IPushProvider`), each with its platform SDK behind a seam owned by the Android head. The server-side wake senders `Bazaar.Server.Notifications.Fcm` and `.UnifiedPush` are built.

A wake remains content-free. The registry never accepts a body for the wake channel, so the lock-screen text stays fixed by the head (doc 29).

## Taint

Notices built from external content are marked by the caller (`sourceTrust`), and the registry does not decide trust. Doc 22 and doc 15 keep the rule that a session with hard taint needs an approval before any outward send. The registry carries the mark; it does not clear it.

**Outbound HTTP [PROPOSED, 2026-11-30].** The FCM and UnifiedPush wake channels build their clients with `ResilientHttpClient.Create` and the Push profile (30 s total, one retry before a response, a breaker per push host, a cap of 64), on top of their no-redirect, no-proxy and checked-connect handlers. Details: doc 05 "Outbound resilience".

## Alert delivery recipient [PROPOSED, 2026-11-30, owner to confirm]

Coordinator decision, recorded here as PROPOSED (nothing in it changes a DECIDED item). Resolves the gap noted in doc 96 WP-A5 Kodo ("push needs a recipient and device-token choice that doc 46 16.1 leaves open").

- **Recipient.** An alert channel for Kodo alerts delivers to the **owner**, as set in the owner's notification settings (whether push alerts are on, and which devices). Not to a role, and not to an address typed into Kodo.
- **Device tokens.** They come from the registrations the Notifications and push modules already keep: the device's `device.registerPush` registration (doc 02; the client side is `Bazaar.Client.Push.Wire`), reached through a wake channel (`IWakeChannel`: `FcmWakeChannel` or `UnifiedPushWakeChannel`). Kodo never stores a token.
- **Port.** `IOwnerWakeTargets` (`Bazaar.Server.Kodo.Abstractions`) lists the owner's wakeable devices as (wake channel id, token) pairs. The Notifications module implements it from the owner's settings and its registrations. Until it does, no implementation exists on the server (the registration handler and store are not built), so Kodo sends no push.
- **Push adapter [built].** `KodoPushAlertChannel` (`Bazaar.Server.Kodo`) is Kodo's `IAlertChannel` for `AlertChannelKind.Push`. It sends one content-free wake per owner device through `INotificationChannelRegistry.TryWakeAsync`, wake kind token `alert`. The FCM and UnifiedPush senders carry the kind only, so the alert id never travels on the push (doc 96 section 8); it lives in the idempotency key (`kodo-alert:<delivery id>:<token hash>`), so a retried delivery wakes nothing twice. The client then reads the alert over its authenticated connection. No devices is a quiet success (no breaker failure); one working device is a success; all failing is a failure for Kodo's channel breaker.
- **Degradation.** `KodoAlertChannels.Resolve` adds the push channel only when both the registry and an `IOwnerWakeTargets` are composed, and `KodoAlertRouting` then keeps `Push` in the severity table only for installs that have it. Manifest: `kodo` lists `notifications` in `SoftDependsOn`.
- **Next steps, not built [PROPOSED].** (1) The Notifications implementation of `IOwnerWakeTargets` plus the server `device.registerPush` handler and store. (2) Email: an `IAlertChannel` that sends id, severity and rule (doc 46 16.1) to the owner's external address through the mail channel (`MailNotificationChannel`), behind the doc 22 outbound gate and never from untrusted text. (3) Webhook: via the existing `KodoWebhookEnvelopeBuilder` in Kodo's Export, with allow list and signing there. Each follows the same rule: the recipient is the owner's settings, nothing is stored in Kodo, and the channel is absent when its registrations are.

## Receipt persistence [PROPOSED, 2026-12-06, owner decision for PR 1898]

Bazaar keeps receipts in Postgres, in its own module `Bazaar.Server.Notifications.Postgres` (component `notifications-postgres`, depends on `notifications`). The table `notification_receipt` (migration namespace `notifications`, `0001`) is keyed by `(channel, key)` and holds a state of `in_flight` or `done`. Reserving a key is one insert, so the same-key rule survives a restart. A `done` row returns its receipt; a failed send deletes its `in_flight` row. An `in_flight` row older than ten minutes belongs to a process that died mid-send and is taken over by the next caller. `NotificationsComponent` registers no store; the host does, and a test registers its own.

## Open questions

1. Wake kind vocabulary: does Bazaar keep its four values, or does the contract carry an open token only? Proposed: open token only; the values stay in Bazaar. Owner to confirm.
2. Approval cards: in the library, or a Bazaar-only channel? Proposed: contract in the library, screens in Bazaar.
3. Mail channel adapter: a separate `Bazaar.Server.Mail` channel that implements the registry contract, or a second library? Proposed: adapter in Bazaar.

## Work packages

- WP-N1 (docs, this PR): this doc and the R-42 update in doc 85.
- WP-N2: create `Module.Notifications` with the contracts above, P-01 to P-08 tests and an xUnit v3 suite. Starts after this PR is merged.
- WP-N3: Bazaar consumes the package; the push and approval code switch to the contracts. Starts after WP-N2 publishes.

## Status of the extraction (2026-11-29)

- The channel-neutral contracts live in `codex-alchemist-dev/Module.Notifications`, pinned as a git submodule at `external/Module.Notifications` (commit 38cd67f). CI checkouts use `submodules: recursive`.
- Bazaar's mail channel is the first consumer: `src/Bazaar.Server.Notifications` adapts `IMailBackend` to `INotificationChannel`. It refuses externally sourced text until the doc 22 outbound gate is wired to it.
- Bazaar's push code (`Bazaar.Client.Push`) keeps the selector and bare-wake handler. The FCM and UnifiedPush `IPushProvider` modules are split out as provider projects (this branch). `IWakeChannel` is the server-side sender, and no server push sender exists yet.
- The status stays PROPOSED until the owner accepts this doc.

The Alert module (doc 96 WP-A7) is a consumer of the registry: `NotificationChannelReminderSink` sends alert reminders over the registered channels a tier policy names, content-free (ids, tier and kind only; a bare wake for a wake channel), and is a no-op when no registry is composed.
