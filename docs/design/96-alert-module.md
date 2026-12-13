# 96. Alert module: named tiers, one alert lifecycle, reminders in the right GCs

Status: PROPOSED (2026-11-30). Owner idea (2026-11-30): "red alert, yellow alert, green alert ... an ALERT module ... a lot of different alert tiers and they're somehow reminded in some GCs as appropriate." Nothing here is DECIDED. Built since WP-A2 (on by default, owner approval 2026-11-30). The owner approved building to this design with the proposed defaults (decision card, 2026-11-30); the doc stays PROPOSED until the owner marks items DECIDED. Where a DECIDED item in doc 02, doc 06, doc 15, doc 24, doc 29 or the DECISIONS-LOG disagrees, that item wins.
Depends on: 94-notifications-channel-registry.md (channels, receipts), 46-kodo-health-module.md (sections 13.4, 16.1, 16.4: the alert model that exists today), 01-gc-data-model.md (GC events), 02-wire-protocol-and-sync.md (streams, content-free wake), 15-security-taint-and-approvals.md (taint, approvals), 24-company-systems-core.md (interrupt stack), BAZAAR-COMPONENTS.md (`ComponentManifest`).
Used by: Kodo, Psych Ward, Council, Gateway and quota, Status incidents, Hardware probe, Dependency watcher, Backup, Setup, the client start screen and the Android quota alerts. All of them stay usable without it.

## 1. What this is, and what it is not

Bazaar already raises many kinds of "look at this" notices, each with its own severity words, its own re-notify rule and its own place to show it (section 2). The owner wants one set of named tiers, such as green, yellow and red, one life cycle (open, acknowledged, resolved), and a rule for when an open alert is brought up again in a GC.

The Alert module is a **thin routing and lifecycle layer**. It does not detect anything, does not deliver anything itself, and does not replace any producer's own record. A producer still owns its facts (a Kodo incident, a Council escalation, a ward admission). It publishes an alert that points at them.

It is **not** the approval system. Doc 15 owns "Tier 0 to Tier 3" for what an actor may do. To avoid a name clash, alert tiers are always written by name (green, yellow, red) and never by number in settings, wire values or docs.

## 2. Survey: every existing alert, severity, tier or reminder concept

"Reuse" says what the Alert module does with it. Evidence is the doc section or code file, checked 2026-11-30 on main (`04cfe333`). `external/Module.Kodo` is a submodule that was not checked out for this survey, so Kodo rows rest on doc 46 and on the client types in `src/`.

| # | Concept | Where it lives | Severity or tier words | Re-notify, escalate | Reuse |
|---|---|---|---|---|---|
| 1 | Kodo alert (health state change, burn rate, forecast, flap) | doc 46 13.4, 16.1, 16.4 (Responder: `AlertRouter`, `AlertDispatcher`, `IAlertChannel`); client `KodoAlertSeverity` in `Bazaar.Client.Kodo` | info, warning, critical (from the state moved into) | Dedupe 30 min, group 60 s, 6 deliveries per 10 min per channel, quiet window, escalation chain role then owner then owner-devices, 15 min for critical (`kodo.alert.escalation_min.critical`) | **Mapped.** Kodo stays the producer of health alerts and keeps its dedupe and chain until the owner decides open question 1. Its severity words map to tiers. |
| 2 | Kodo incident (internal record) | doc 46 16.3, 16.4 | incident severity | notifications go through the Responder router | Producer. One alert per incident event. |
| 3 | Public status incident | doc 77 (incident phases) | status phases | owner publishes | Producer for a draft awaiting the owner (yellow). The public record stays doc 77's. |
| 4 | Hardware drift event | doc 74 (`hardware.drift.notify_severity`, `DriftSeverity`) | info, warn, error | feeds Kodo and the issue filer | Producer through Kodo today. Direct publish optional. |
| 5 | Dependency finding | doc 71 (`deps.watcher.findings.minSeverity`, `FindingSeverity`) | info, low, medium, high | high raises a Kodo non-critical alert | Producer. Keeps its Kodo path. |
| 6 | Council escalation to the owner | doc 10 "Escalation" (`council.escalation_renotify_hours`, default 4) | none (a state, `Escalated`) | re-notify every 4 h, no timeout decision | Producer (yellow). **The 4 h re-notify becomes the yellow reminder policy for this alert kind**, not a second timer. |
| 7 | Owner decision card and approval request | doc 15 (Tier 2 approvals), doc 94 `IApprovalCardChannel`, wake kind "owner decision" (doc 02, doc 29, C41) | Tier 0 to 3 (permission classes) | request cap per agent, expiry hours | **Not an alert.** Stays in doc 15. An approval may publish a companion alert so it is reminded. |
| 8 | Interrupt stack and `emergency` tag | doc 24 section 3 (C35 DECIDED), doc 09 (`schedule.emergency_bypasses_*`), doc 01 `emergency` GC type | emergency or not | none | Consumer-side lever only (section 8). The Alert module never pushes an agent-to-agent interrupt. |
| 9 | Psych Ward admission and triggers | doc 26 (loop-guard trip, repeated failure, canary) via `IWardTriggerIntake` | admission or not | `ward.*` settings | Producer (yellow) so the owner and the agent's GC peers see it. Admission itself stays the Ward's rule. |
| 10 | Config error | doc 09 error table ("Alert the owner") | none | none | Producer (red when it stops work). |
| 11 | Quota near limit | doc 23 (`observatory.near_limit_percent`), doc 05 quota; Android opt-in quota alerts (doc 29) | near-limit flag | opt-in push | Producer (yellow at near limit, red at exhausted). Reuses the existing opt-in wake. **Built** (`Bazaar.Server.Observatory` `QuotaAlertSweep`): a one-minute Jobs recurring job (`observatory.quota_alerts`, in-process timer fallback without Jobs) reads the lane views, never a read path; one alert per lane, fingerprint `quota.near:{provider}:{model_class}`, producer `quota`, ids only; yellow at near limit (reusing `observatory.near_limit_percent`, no new setting), red at daily exhausted, spend capped or 0% left; resolved when the lane is back under; a no-op without Alerts. |
| 12 | Setup warnings | doc 45 (second factor optional with a warning, step 9 sources), doc 05 (free tiers may train on prompts, ack stored) | warning | none | Producer (green or yellow) so a skipped warning is not forgotten. Acknowledgements stay doc 05's. |
| 13 | Backup RPO warning | doc 33 (offsite target `none`: RPO local-only) | warning | none | Producer (yellow while `backup.offsite_target` is `none`). |
| 14 | Host health thresholds | doc 03 (`host.health.disk_used_warn_percent`, memory growth) | warn | via Kodo | Reached through Kodo. |
| 15 | Mail screening: scam quarantine, DNS check Pass, Warn, Fail | doc 22, doc 15 | quarantined, `Warn`, `Fail` | none | Producer (green for a quarantine notice, yellow for a DNS `Fail`). Quarantine itself is unchanged. |
| 16 | Unverified module warning | doc 48 (install card warning, not dismissible) | warning | none | Not an alert. It is an install-time gate and stays there. |
| 17 | Verification gate, agent-safety anomaly, audit anomaly | code: `GateSeverity` (`Bazaar.Server.Verification.Abstractions`), `AnomalySeverity` in both `Bazaar.Server.AgentSafety.Abstractions` and `Bazaar.Server.AuditAnomaly.Abstractions` | each its own enum | none | Producers by mapping. Two separate `AnomalySeverity` enums already exist; the Alert module does not add a third and does not rename theirs. |
| 18 | TUI and client ops severity | code: `OpsSeverity` in `Bazaar.Client.Tui.Dashboard` | its own enum | none | Consumer: shows the tier (section 7). |
| 19 | Language diagnostics (Luau, Godot) and manifest issues | code: `LuauSeverity`, `GodotDiagnosticSeverity`, `DependencyManifestIssueSeverity` | compiler-style | none | **Out of scope.** These are diagnostics, not operational alerts. |
| 20 | Wake priority (mentions, DMs, owner decision, quota) | doc 06 wake reasons, doc 13 Skimmer cap, doc 02 `WakeHint(string Kind)` | wake kind | n/a | Consumer lever (section 8). The wake kind set is DECIDED; see open question 3. |
| 21 | Alert fatigue measure | doc 46 13.4 (count per week, acknowledged within 15 min, false positives) | n/a | n/a | Generalised: the Alert module computes it for all producers. |

What the table shows: severity words differ in at least eight places (info, warning, critical; info, warn, error; info, low, medium, high; and per-module enums), only Kodo has acknowledgement and escalation, only Council has a fixed re-notify, and nothing re-posts an open condition in a GC.

## 3. Module shape

Everything is a module (owner principle). Names follow the repo rules (doc 40, `Bazaar.<Module>` and `Bazaar.<Module>.Abstractions`).

| Project | Holds | Depends on |
|---|---|---|
| `Bazaar.Server.Alerts.Abstractions` | `IAlertPublisher`, `IAlertSubscriber`, `AlertTier`, `AlertRecord`, `AlertState`, `IAlertPolicyProvider`, `IAlertSeverityMap`, the `ComponentManifest` fact names. No Bazaar vocabulary beyond ids and kind tokens. | `Cdax.Core` contracts only |
| `Bazaar.Server.Alerts` | Tier registry, lifecycle state machine, reminder scheduler logic, policy evaluation, GC reminder rendering rule. Pure logic, `TimeProvider` only, no I/O. | Abstractions |
| `Bazaar.Server.Alerts.Postgres` | `alert` and `alert_event` tables (migration namespace `alerts`), idempotent publish by fingerprint. Provider module, separate repo-ready project. | Alerts, Database module |
| `Bazaar.Client.Alerts` (+ `.Avalonia`) | Alerts pane, tier badge, acknowledge and snooze controls, start-screen tile. Client modules carry the feature, `Bazaar.Client.Core` gets none (CLAUDE.md). | Client contracts |

Manifest (all facts in the manifest, nothing in a host):
- Id `alerts`. `provides`: `alerts.publish`, `alerts.subscribe`.
- Soft dependencies only (degradation in section 9): `notifications`, `jobs`, `tabula`, `settings`, `gc`, `kodo`.
- **Installed state [PROPOSED]:** optional and uninstallable, `enabledByDefault` true on a new install because the producers in section 2 would otherwise lose their reminders (open question 6). Uninstalling keeps data, as for every module (owner, 2026-11-30). Clients rebuild without the pane.
- Bazaar.Server and `Bazaar.Server.Host` gain no alert code. They list the module the way they list any other.

## 4. Tiers

An alert tier is a row, not an enum, so the owner can rename, add or remove tiers. The registry ships three.

| Tier key | Meaning | Default colour token (theme file, doc 41) | Maps from (defaults) |
|---|---|---|---|
| `green` | Informational. Worth a line, needs nothing. | `Bazaar.brush.alert.green` | Kodo info; drift info; setup notices |
| `yellow` | Needs attention soon. | `Bazaar.brush.alert.yellow` | Kodo warning; drift warn; findings medium; Council escalation; ward admission; quota near limit |
| `red` | Act now. | `Bazaar.brush.alert.red` | Kodo critical; drift error; findings high; config error that stops work; quota exhausted |

Rules:
- Setting `alerts.tiers`: an ordered list of 2 to 6 tier keys with rank, display name and theme token. Shipped value: green, yellow, red. Changes are audited.
- **Floors, not settings** (round 13 rule): the highest-ranked tier is never covered by a quiet window and never auto-resolved by a producer's silence. A red alert is cleared only by its producer's resolution or by a human acknowledgement-and-resolve (section 5). Settings may tighten, never loosen below this.
- A producer declares its severity words and their tier mapping in its manifest (`alerts.map.<producer>`). The operator may override the mapping in settings. The Alert module never edits a producer's own severity enum.
- Tier is part of the alert, and an alert may be **raised** in tier (for example an unacknowledged yellow becomes red after `alerts.tier.yellow.escalate_to_red_hours`, default off) but is never silently lowered. A lowering needs the producer to publish a new state, and is recorded.

## 5. Alert record and life cycle

```text
alert(alert_id, producer, kind, fingerprint, tier, state, subject_ref, payload_ids jsonb,
      source_trust, opened_at, ack_by, ack_at, resolved_at, resolution_kind,
      next_reminder_at, reminder_count, snoozed_until)
alert_event(alert_id, seq, kind, actor_kind, actor_id, at, detail jsonb)   -- append-only
```

- `producer` is a module id, `kind` an open token (`kodo.health`, `council.escalation`, `ward.admission`). `fingerprint` is the dedupe key: producer, kind and subject. Publishing the same fingerprint again updates the open alert (and may raise tier) instead of creating another, which matches the idempotent send rule of doc 94.
- `subject_ref` points at the producer's own record (incident id, vote id, agent id, GC id). `payload_ids` holds identifiers only, in the doc 46 15.3 identifier shape. **Alert text is never stored with content.** The display line is built in the client from the kind and ids, so an alert is content-free everywhere it travels (push, email, GC line).
- `source_trust` carries the producer's taint mark (doc 15). The module carries it and never clears it.

States and moves:

| State | Entered by | Leaves to |
|---|---|---|
| `Open` | publish | Acknowledged, Snoozed, Resolved, Expired |
| `Acknowledged` | an allowed principal acknowledges (below) | Open (producer re-fires at a higher tier), Resolved |
| `Snoozed` | an allowed principal snoozes until a time (cap `alerts.snooze_max_hours`, default 24; never for the top tier unless acknowledged first) | Open when the time passes, Resolved |
| `Resolved` | producer says resolved, or an allowed human resolves | terminal; reopening publishes a new alert with `reopened_from` in detail |
| `Expired` | producer declared a lifetime (`expires_at`) and it passed with no resolution | terminal |

Who may act:
- Acknowledge or snooze **green and yellow**: the owning role (producer-declared, default `owner`), the owner, or a human with the role. An agent that owns the subject may acknowledge its own green and yellow alerts.
- Acknowledge or resolve **red**: only the owner or a human holding the owning role. **An agent's acknowledgement never counts as human approval** (doc 01 permissions, doc 15). Agents may comment, not clear red.
- A resolve by anyone writes an `alert_event` with the actor, so the Kodo "acknowledged within 15 minutes" and false-positive measures (doc 46 13.4) can be computed for every producer.

## 6. Reminder and escalation policy

One policy row per tier, in settings (the table in section 11 holds the keys). Defaults are PROPOSED:

| Tier | First line | Reminder while Open (not acknowledged) | Reminder while Acknowledged | Escalation if not acknowledged | Quiet window |
|---|---|---|---|---|---|
| green | on publish, in the digest only | none | none | none | applies |
| yellow | on publish | every 4 h of the owner's waking schedule (matches Council's 4 h), at most 6 | one "still open" line per day, at most 3 | after 24 h raise to red only if `alerts.tier.yellow.escalate_to_red_hours` is set (default off) | applies |
| red | on publish, immediately | every 15 min until acknowledged (matches Kodo's critical window), at most 8, then every hour | every 4 h until resolved | chain: owning role, then owner, then owner devices (Kodo 16.4 chain); each step is a journal event | never applies |

- **Reminders are scheduled by the Jobs module** (the lease and retry queue owner, `concept-owners.txt`). The Alert module writes `next_reminder_at` and enqueues one job; it holds no `FOR UPDATE SKIP LOCKED` of its own. Without Jobs it degrades to an in-process timer that is lost on restart and says so (section 9).
- **Delivery goes through the doc 94 registry.** The Alert module makes no channel of its own. It asks for a `NotificationRequest` per channel its policy names and reads the receipts. Dedupe, per-channel rate limits and breakers stay with the existing owners (the Kodo `CircuitBreaker` and the registry), so there is no second breaker or second rate limiter.
- **Per-agent schedules are respected.** A reminder to an agent waits for that agent's shift (doc 09); a reminder to the owner follows the owner's schedule. Red bypasses quiet windows and curfew for the owner only. It does not bypass vacation or curfew for an agent, and it does not push an interrupt (section 8).
- **Fatigue guard:** a global cap `alerts.reminders_per_hour_per_recipient` (default 12). Over the cap, further reminders fold into one summary line, and the summary lists the count by tier. Red is counted separately, with a higher budget, like Kodo's critical budget.
- The Kodo rules (dedupe window, grouping, flap handling, burn-rate windows) stay in Kodo for Kodo alerts. The Alert module applies its tier policy on top of what Kodo publishes, and does not re-dedupe within Kodo's windows.

## 7. How alerts show in GCs, and how they are re-reminded

GCs are the coordination system, and events serve GCs (CLAUDE.md). The Alert module therefore adds events to GCs. It does not replace the GC, the client pane or the push channels.

**Where a line goes** (first match wins, all settings):
1. The subject's own GC when the alert has one (a PR alert in the PR GC, a Council escalation in its project GC, a ward admission in the ward GC).
2. The GC of the owning role or agent team named in the producer's manifest.
3. `alerts.default_gc` (default: the General Bazaar GC, doc 01 `general`).
4. No GC: the alert lives in the client pane and notification channels only. This is the state when the GC module is absent.

**What the line is.** One `system` `gc_event` (an existing registered kind, so the alerts migration does not depend on the GC module) whose payload `kind` is `alert.opened`, `alert.raised`, `alert.escalated`, `alert.reminder`, `alert.summary`, `alert.acknowledged` or `alert.resolved`, with the alert ids, tier, kind token and subject ref. The author is a fixed system principal. A producer names the subject's own GC with the id key `gc` in its payload ids. Events are append-only, so a reminder is a new event and never an edit. The client renders the line from the ids: tier badge, plain text from the kind, and a link to the producer's record. The event rows carry `source_trust`, taint and the system author like any system event (doc 01).

**How it stays readable.**
- A reminder is posted only while the alert is Open (or Acknowledged on the slower policy). If fewer than `alerts.gc.min_lines_between` GC messages (default 20) have passed since the last alert line in that GC, a non-top-tier reminder is skipped and the next one follows the tier's own interval (it is not queued). The top tier is never held back. After a restart the busy check starts empty.
- Several alerts reminded in the same GC in the same minute fold into **one** summary event ("3 open: 1 red, 2 yellow") that lists the ids.
- A resolved alert posts exactly one closing line and its reminders stop.
- **Mentions:** a reminder `@mentions` the owning agent or human only for yellow and red, and only a human or the owning agent is mentioned, never an arbitrary agent. Existing wake rules apply unchanged (doc 06 and doc 13): a mention wakes an agent, and an unmentioned line goes to the digest. Green lines never mention.
- **Thinking GCs** (agent plus owner) never receive alert lines. They are not part of another agent's context (C11).

**Other consumers.**
- The client **start screen** (CLAUDE.md, "what changed while away") gets an open-alerts tile grouped by tier. The Alerts pane lists, filters and acknowledges.
- **Android:** the existing content-free wake kinds do not change (open question 3). Opt-in quota alerts keep working through the existing opt-in.
- **Kodo** shows the tier next to its own state word. **The server TUI** (doc 58) and `OpsSeverity` render the tier colour.
- **Status incidents** (doc 77) can subscribe to red alerts of kinds the operator selects, to raise an incident suggestion. Publication stays the owner's.

## 8. Wakes, interrupts and the Psych Ward

- **No agent-to-agent interrupt.** Doc 24 says agents never interrupt agents and the `emergency` bypass belongs to the owner. The Alert module never pushes an interrupt frame. A red alert **may** ask the Interrupt System for an `emergency` push only when `alerts.red.emergency_interrupt` is on (default off, Tier 2 to turn on) and only as source `system`, which doc 24 already lists as a source [PROPOSED there]. A vacation bypass for the owner stays the owner's.
- **Wake kind.** Alerts use the existing wake mechanism: a bare hint with a kind token and no content (C41). The kind token for alerts is open question 3. Until the owner answers, red alerts reuse the opted-in quota-alert kind and the owner-decision kind where an approval is attached.
- **Psych Ward.** The Ward is a producer: an admission, a failed discharge check and a repeated-failure trigger publish yellow alerts. The Alert module never admits or discharges anyone. A red alert on an agent's own work does not change that agent's schedule or capabilities. Loop-guard trips keep going to the Ward (C34, DECIDED) and nowhere else.
- **Skimmer.** Alert lines are system events. The Skimmer may score them like any message but the module sets no override of the Skimmer's wake cap (doc 13). Red lines that mention an agent follow the mention rule.

## 9. Degradation (nothing hard-coded, nothing fails)

| Missing module | Result |
|---|---|
| Alerts itself | Every producer keeps its own mechanism exactly as today (Kodo router and chain, Council re-notify, Ward, doc 15 cards). The pane and tile are absent. No error, no repeated warning. |
| Notifications (doc 94) | In-client and GC lines still work. Push and email reminders are skipped and the pane says so. |
| Jobs | In-process timer, lost on restart. The pane shows "reminders may be late after a restart". |
| Tabula | Alert events still go to `alert_event`. The Tabula copy is skipped and the audit panel states it. |
| Settings | Shipped defaults. |
| GC module | No GC lines. Pane and channels only. |
| Kodo | Kodo alerts do not appear. Other producers work. |
| Postgres provider | The pure core refuses to start with a clear message. No in-memory production store (arch test `NoFakeInProductionCompositionTests`). |

A producer that publishes when the module is absent gets a no-op from the `IAlertPublisher` seam and its own path keeps working. The module is never required.

## 10. Audit, privacy and security

- **Audit via Tabula:** publish, tier change, acknowledge, snooze, resolve, escalate, setting change. The `alert_event` log is the module's own append-only record. The Tabula copy is the tamper-evident one.
- **Content-free payloads:** identifiers only (doc 46 15.3 shape). Push carries the alert id only, email carries id, tier and kind. The client resolves the ids over the authenticated connection (C41).
- **Taint:** the `source_trust` mark is carried, never cleared. A hard-tainted alert cannot be acknowledged by an agent session, and an alert text is never fed to an agent as an instruction. An alert published from external content (for example a scam-mail quarantine) is rendered as a reference, not as text from the sender.
- **Spoofing:** only a module holding the `alerts.publish` grant can publish, checked from its manifest. A producer may publish only for kinds it declares.
- **Rate limit:** a per-producer publish cap (`alerts.publish.per_minute`, default 60) with a breaker so a flapping producer cannot flood GCs. The overflow is counted and shown, not dropped silently.
- **Privacy:** instances are private by default. Alerts about a person's data (DM access request, erasure) carry only ids and are visible to the people the subject GC allows, not to everyone.
- **Never an approval:** acknowledging an alert grants nothing. Approvals stay doc 15's.

## 11. Settings

Rows follow the doc 03 format. Prefix `alerts.`. All are PROPOSED. "Audit" means the change is audited; "Owner" means a change needs owner approval.

| Key | Type | Default | Scope | Who | Notes |
|---|---|---|---|---|---|
| `alerts.tiers` | ordered list | green, yellow, red | install | operator | 2 to 6 tiers; the top tier keeps the floors in section 4 |
| `alerts.map.<producer>` | map | producer manifest | install | operator | severity word to tier |
| `alerts.default_gc` | gc ref | General Bazaar | install | operator | |
| `alerts.gc.min_lines_between` | int | 20 | install | operator | quiet-moment rule |
| `alerts.policy.<tier>.reminder_interval_min` | int | green off, yellow 240, red 15 | install | operator | floor 1 min for red, ceiling 24 h |
| `alerts.policy.<tier>.reminder_max` | int | green 0, yellow 6, red 8 | install | operator | |
| `alerts.policy.<tier>.channels` | list | green: in-client; yellow: in-client, gc; red: in-client, gc, push, email | install | operator | doc 94 channel ids |
| `alerts.policy.<tier>.escalation_min` | int | red 15, others off | install | operator | follows `kodo.alert.escalation_min.critical` for Kodo alerts |
| `alerts.quiet_window` | daily window | off | install | operator | never applies to the top tier |
| `alerts.tier.yellow.escalate_to_red_hours` | int or off | off | install | operator | |
| `alerts.snooze_max_hours` | int | 24 | install | operator | |
| `alerts.reminders_per_hour_per_recipient` | int | 12 | install | operator | |
| `alerts.red.emergency_interrupt` | bool | false | install | owner | Owner (Tier 2); system source only |
| `alerts.publish.per_minute` | int | 60 | install | operator | per producer |
| `alerts.retention_days` | int | 365 | install | operator | resolved alerts; `alert_event` rows only shrink by retention, never edit |
| `alerts.notify.recipients` | list | none | install | operator | `channel_id=recipient` entries (an address, a device token) for the notification channels; a channel with no entry is skipped. Added in WP-A7 |

## 12. Tests

- **Pure core (xUnit v3, injected `TimeProvider`, in-memory fakes only):** lifecycle table in section 5, tier raise and never-lower rule, policy evaluation, reminder interval and max, fold rule, fatigue cap, floors (top tier never quieted, never auto-resolved), agent cannot clear red, taint carried.
- **Contract tests:** `IAlertPublisher` no-op when the module is absent; manifest facts; publish only of declared kinds.
- **Degradation tests:** each row of section 9.
- **Architecture tests:** no second `CircuitBreaker`, no `FOR UPDATE SKIP LOCKED` in `Bazaar.Server.Alerts` (existing `ConceptOwnerTests`); no reference to `Bazaar.Server.csproj`; no feature code in Host or Client.Core; manifest present; no new severity enum outside Abstractions. If the owner accepts section 13's concept, add a row `alert-lifecycle | external or src prefix of the module | \b(class|record)\s+AlertRecord\b` to `concept-owners.txt`.
- **Client:** `Avalonia.Headless` test for the pane, tier badge and acknowledge control (CLAUDE.md).
- **Integration (Docker, Postgres):** publish idempotency by fingerprint, reminder job lease, GC line rendering and the fold rule.

## 13. Work packages (nothing starts before approval)

- **WP-A1 (docs, this PR):** this doc, README index row. No DECISIONS-LOG change: nothing is DECIDED.
- **WP-A2 [built in the stacked code PR]:** `Bazaar.Server.Alerts.Abstractions`, the pure core (tiers, lifecycle, reminder fold, shipped policies), settings registration and the component. The component is on by default (owner approval, 2026-11-30) once WP-A3's store is composed, and is listed in the host distribution. The per-tier `alerts.policy.*` keys were built in WP-A7 (below).
- **WP-A3:** `Bazaar.Server.Alerts.Postgres` (migrations, idempotent publish), Jobs reminder wiring, Tabula audit.
- **WP-A4:** GC event kinds registered in doc 01, GC line rendering and the fold rule, mention rule.
- **WP-A5:** producer adapters, one PR each, none required for the others: Kodo (map plus publish), Council escalation, Ward, quota [built], backup RPO, setup warnings.
- **WP-A5 Kodo [built in the stacked code PR]:** `Bazaar.Server.Kodo` runs ONE shared Kodo `AlertRouter` and `AlertDispatcher` behind `KodoAlertService`. The router is thread-safe since Kodo #18 (pin `6bdcaa7`), so the service holds no gate of its own and the monitor, the timer, the acknowledgement path and the incident notifier all call the same instance. The monitor raises `KodoAlerts.FromStateChange` and `FromEvaluation` (flap) after each pass; a 30-second timer flushes groups and escalates unacknowledged critical alerts (`kodo.alert.escalation_min.critical`). The router is told only about channels that have an implementation, and today that is `KodoAlertChannel` (InClient), which mirrors each delivery as a tier alert. Acknowledging or resolving a Kodo alert in the Alert module stops Kodo's escalation of it (`KodoAlertAcknowledgeSubscriber`). Not wired, and why: the push, email, webhook, GC-post and report channels have no `IAlertChannel` adapter yet (push needs a recipient and device-token choice that doc 46 16.1 leaves open). **Incident notifications are built:** `Bazaar.Server.Kodo` registers one `IncidentNotifier` over that shared router and dispatcher, and `KodoIncidentsComponent` passes it to the `IncidentController`. An incident opened, resolved or closed is routed as category `kodo.incident` (fingerprint `kodo.incident:<id>`), reaches the Alert module through `KodoAlertChannel` (kind `kodo.incident`), and shares dedupe, grouping, rate limits and breakers with state-change alerts (doc 46 16.9). Without the Alert module the notice still goes through Kodo's own routing.
- **WP-A6 [built in the stacked code PR]:** `Bazaar.Client.Alerts` and `.Avalonia` (the Alerts pane, tier badge, acknowledge, snooze and resolve controls, a summary tile control), and the server surface they read: `Bazaar.Server.Alerts.Http` (`GET /alerts`, `POST /alerts/{id}/acknowledge`, `/snooze`, `/resolve`, content-free `AlertDto` rows in `Bazaar.Contracts.Alerts`) plus an "Open alerts" start-screen dashboard section (counts per tier, owner only). The routes are owner-only for now: the HTTP principal carries no roles, so a person acting through an owning role is a later step. A server without the module answers 404 and the pane says so and shows no tile. The pane's tier colour is the tier's theme token with a fallback to the health colours, and the tier word always shows. **TUI tier colour [built in the stacked code PR]:** the ops dashboard has its own small read-only port, `IOpsAlertSource` (`Bazaar.Client.Tui.Dashboard.Abstractions`), implemented by `StoreOpsAlertSource` in `Bazaar.Server.OpsPorts` over the alert store. The TUI is its own process with the operator's database reference, so it reads the store directly (the same way it reads the audit log) and does not call the owner-only `GET /alerts` route, which needs a bearer credential the TUI does not hold. The health overview draws an "Open alerts" section (alerts still Open, most urgent first) with the tier name always shown in brackets. Colour is by rank position, not by name: the top tier is red, the lowest green and any tier between yellow (`AlertTierSeverity`), using the TUI's existing palette (no new colours). The line carries the kind token only, never alert text. With no Alert module (no store, no table, or a failing read) the section is simply not drawn and nothing errors. Open alerts do not feed the red banner or the bell; that stays Kodo's failures only (doc 58 section 3a). Tier names and ranks come from the shipped tier registry in the TUI process; a tier key it does not know shows as its own key at a middle rank, never green. Operator-renamed tiers (`alerts.tiers`) are not read by the TUI yet.
- **WP-A7 [built]:** settings, the reminder sink and the wizard step.
  - **Settings are read.** `AlertSettingsBridge` reads the settings store (`ISettingStore`, soft: without a store the shipped defaults stay) at the start of every reminder pass, so a change applies within a minute and is audited by the settings module. It feeds `alerts.tiers` (the tier registry is replaced in place; a change that would drop a tier a live alert still holds waits until those alerts are done), the per-tier policy, `alerts.tier.yellow.escalate_to_red_hours`, `alerts.gc.min_lines_between` and `alerts.default_gc` (the GC line options, `AlertGcOptions` is registered), `alerts.snooze_max_hours`, `alerts.publish.per_minute`, `alerts.reminders_per_hour_per_recipient` (per target and hour, single lines first, then one summary; the top tier has twice the budget), `alerts.quiet_window` (UTC, may wrap midnight, never holds the top tier) and `alerts.notify.recipients`. `alerts.red.emergency_interrupt` and `alerts.retention_days` are read into `AlertRuntimeSettings` but nothing acts on them yet: the interrupt push and a store prune are not built. `alerts.default_gc` other than `general` stops GC fallback lines, because only the general GC can be resolved today.
  - **Per-tier keys.** `alerts.policy.<tier>.reminder_interval_min` (0 is off, 1 to 1440), `reminder_max`, `channels` (reserved tokens `in_client` and `gc`, plus doc 94 channel ids) and `escalation_min` are registered for the tier names `blue, green, yellow, orange, red, black` (the shipped three and the names the wizard offers). A tier key outside that list takes the shipped default for its rank. Floors: the top tier always reminds (a zero interval falls back to 15 minutes, and a name that may be top refuses 0), and no quiet window holds it. A tier whose channels leave out `gc` posts no GC line. `escalation_min` is carried in the policy for the owner chain, which is not built.
  - **Notification sink.** `NotificationChannelReminderSink` (in `Bazaar.Server.Alerts`, a soft dependency on the Cdax channel registry of doc 94) sends each due reminder over the registered channels the tier policy names, to the recipients in `alerts.notify.recipients`. Text channels get ids, tier keys and the kind token only; wake channels get a bare wake of kind `quota` (open question 3: red reuses the opt-in quota kind). A hard-tainted alert marks the notice as external, so a channel behind the outbound gate refuses it. Without a registry the sink is a no-op. Not done: the per-recipient hourly cap counts GC and notification lines per reminder target, not per person.
  - **Wizard step.** `AlertTiersStep` is an optional step after scam mail: "Change the alert tiers?" defaults to no and writes nothing; yes offers the six names lowest to highest, writes the chosen 2 to 6 to `settings.alerts.tiers` in rank order, and fewer than two keeps green, yellow and red.

## 14. Open questions for the owner

1. **Kodo's router.** Keep Kodo's `AlertRouter`, dedupe, rate limits and escalation chain inside Kodo (this doc's default), or move the generic parts into the Alert module so Kodo becomes a pure producer? Proposed: keep for now, move later when a second producer needs the same dedupe. Moving would change doc 46 sections 16.1 and 16.4 and needs an owner decision.
2. **Tier names and count.** Green, yellow, red as shipped? Add a fourth (for example blue for "info only, never reminded" or black for "outage")? Proposed: ship three, the operator may add up to six.
3. **Wake kind.** Doc 02 and doc 29 fix three wake kinds (mention, DM, owner decision) plus opt-in quota alerts (C41 DECIDED). Should red alerts get a fourth bare wake kind `alert`, or reuse the opt-in quota kind? Proposed: reuse until you say so. Adding a kind changes doc 02 and doc 29, which only the owner can do.
4. **System-source emergency interrupt** (section 8). Keep it off by default and available behind a Tier 2 setting? Proposed: yes.
5. **Which GC** gets alert lines when the subject has none: the General Bazaar GC (proposed), or a dedicated `alerts` GC type?
6. **Default install.** Install this module by default (proposed, so reminders exist from the start) or leave it optional and off, as most non-integral modules are?
7. **Agents acknowledging yellow.** May an agent that owns the subject acknowledge its own yellow alerts (proposed), or only humans?
8. **Concept owner.** Add `alert-lifecycle` to `concept-owners.txt` once built, so a second alert state machine fails the architecture test (proposed).
