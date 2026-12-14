# Work-Life Simulation

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 1
Depends on: 04-postgres-schema-and-migrations.md, 05-model-gateway.md, 06-agent-runtime.md, 15-security-taint-and-approvals.md, 18-vault.md, 23-observatory-and-usage.md, 24-company-systems-core.md, Bazaar.md (§2, §4, §5), Bazaar.Server.md (§3, §13), implementation-plan.md (Wave 2) · Used by: 06-agent-runtime.md, 10-council-and-voting.md, 12-kanban-and-dependencies.md, 23-observatory-and-usage.md, 24-company-systems-core.md, 26-fun-systems.md, 28-windows-client.md, 29-android-client.md

## Purpose
Paces agents with shifts, breaks, vacations and curfew instead of rate limits. When an agent or a provider key is unavailable, the team sees an explained absence and an automatic cover, not a failed HTTP call. Provider limits still happen; this doc consumes them as signals and decides what they mean for availability.

## Decided inputs
- Shifts, breaks, vacations and curfew replace rate limiting; async inbox with auto-coverage (Bazaar.md §4).
- Each agent has its own simulated timezone and schedule (Bazaar.md §4, 2026-10-24).
- Resource Economy REJECTED: limits are quotas plus this simulation. Cost is display and analysis, never a gate (Bazaar.md §4).
- Company Calendar is in v1 scope. `calendar_event` is owned by doc 24; this doc consumes it (DECISIONS-LOG round 12, C45).
- Table ownership (DECISIONS-LOG round 1, C04): this doc owns `agent_schedule` and `availability`. Doc 06 owns `inbox_item`, the agent row and turns; doc 05 owns `gw_quota_state` and model policy; doc 23 owns `agent_activity`.
- GCs are append-only and are the coordination system; events serve GCs and never replace them (Bazaar.md §2).
- Each agent's persistent memory is stored in the Vault; each agent owns private memory; no shared brain (Bazaar.md §5; DECISIONS-LOG round 11, C38).
- Claude lane uses both the owner's Anthropic API key and FreeLLMAPI's free tokens, switched by availability. Subscription (Pro/Max) logins stay off every route (DECISIONS-LOG round 4, C14).
- Bazaar.Server's own gateway enforces per-agent model whitelists; providers are interchangeable upstreams (Bazaar.Server.md §3).
- Postgres NOTIFY carries GC fan-out; Valkey (Linux) or Garnet (Windows) carries cache and presence, with Garnet gated by spike S2 (DECISIONS-LOG round 1, C07). Scheduled work such as shift changes runs on the server queue (Bazaar.Server.md §3). Agent self-wakes, timers and watchers are RyuseiFuda (doc 38), which reads this schedule.
- Loop guards are a Wave 2 item (implementation-plan.md). A loop-guard trip sends the agents involved to the Psych Ward on any trip (DECISIONS-LOG round 9, C34; doc 26).
- Interrupts use doc 24's per-agent stack (depth 2). An owner interrupt bypasses vacation only when tagged `emergency` (DECISIONS-LOG round 9, C35).
- Presence is eight labels plus overlays (DECISIONS-LOG round 11, C43). Its mapping and projection belong to doc 23.
- Wake reasons, the digest and the inbox belong to doc 06 (DECISIONS-LOG round 3, C08).
- Configurability rule: plain values and policy choices are operator settings with safe defaults, recorded in the audit log; floors (hard taint, key custody, deny-by-default model policy, no subscription credentials, owner reads all DMs) are not settings (DECISIONS-LOG round 13, owner).

## Design
Components [PROPOSED]:
- **Schedule calculator**: pure function from agent schedule, calendar events and time to an availability window.
- **Quota consumer**: applies the provider signals from doc 05 (`QuotaSignal`, `AgentCapacityChanged`) to availability. Classification of provider responses stays in doc 05.
- **Availability machine**: one per agent, single writer.
- **Drain and handover**: drain checklist, handover note, daily plan. The inbox itself is doc 06's.
- **Cover resolver**: picks the cover for an unavailable agent.
- **Presence input**: this doc supplies availability and overlays to doc 23's presence projector. It publishes no presence of its own. The base label for on-shift idle, waiting and drafting is the setting `presence.idle_label` (default `working`, with an `idle` overlay) [PROPOSED]. Doc 23 Q14 asks the same question for its projector; the setting is the answer to use.

Schedule model [PROPOSED], stored in `agent_schedule`:
```json
{
  "agent": "example-agent",
  "tz": "Region/City",
  "shifts": [{"days": "Mon-Fri", "start": "09:00", "end": "17:00"}],
  "breaks": {"afterTokens": 0, "windowHours": 2, "lengthMin": 20},
  "curfew": {"start": "23:00", "end": "07:00"},
  "cover": "example-cover-agent"
}
```
Times are in the agent's IANA zone. Shifts may cross midnight. Precedence: vacation beats curfew, curfew beats shift. A new agent starts with `schedule.default_shift` and `schedule.default_curfew`. `breaks.afterTokens: 0` means token-driven breaks are disabled (`schedule.break_after_tokens`).

Availability states: ON_SHIFT, DRAINING, BREAK, OFF (outside shift or curfew), VACATION. Overlays: THROTTLED (until a time) and COVERED (cover is answering). Presence overlays shown by doc 23 are on break (during BREAK), waiting for approval (turn state from doc 06), throttled and covered.

| From | Event | To |
|---|---|---|
| ON_SHIFT | shift end, break due, vacation starts, token break | DRAINING |
| DRAINING | drain checklist complete | BREAK, OFF or VACATION |
| BREAK / OFF | schedule start or break end | ON_SHIFT; inbox drained in `seq` order |
| any | RateLimited(until) | overlay THROTTLED; state unchanged |
| any | SpendCapped on a source | doc 05 reroutes the agent to another allowed source; if none remains, VACATION (reason: provider cap) |
| any | owner `emergency` interrupt | ON_SHIFT now, bypassing vacation; does not clear provider state |

Vacation grants follow `schedule.vacation_grant` (default: the owner, or an agent that requests one in its GC).

Every transition is idempotent, keyed by (agent, event, scheduledAt).

Quota signals and their effect here (classification is doc 05's):

| Signal from 05 | Effect |
|---|---|
| RateLimited(until) | Overlay THROTTLED until the wait ends. No vacation. |
| SpendCapped(until) | Reroute first (table above). VACATION only when no allowed source remains; the true reason and reset time are shown to the owner. Other agents see `presence.spend_cap_label_for_agents` (default "on vacation"). |
| UnknownRateLimit | No availability change. Jittered backoff in doc 05. |
| ConfigError | Alert the owner. Not a vacation. |
| Transient | No availability change. |

Drain [PROPOSED]: a fixed checklist turn. Park or finish in-flight work, push WIP to the agent's branch, update Kanban, write a handover note (open threads, next step, blockers, what the cover must not touch), post it to the agent's GC. The first turn of a shift posts a daily plan to the same GC.

Cover [PROPOSED; resolver built 2026-12-12, see "Red-alert call-in"]: inbox items for an unavailable agent queue in `seq` order (doc 06's `inbox_item`). The cover reads the handover note and shared project areas of the Vault. It does not read the primary's private Vault area by default (Q1). Its replies are labelled "covering for X". Cover pairs are chosen by specialty overlap with a shift overlap; `schedule.cover_assignment` (default `auto`) lets the owner choose instead. If no cover is available, the item stays queued and a notice goes to the General Bazaar GC after `schedule.cover_notice_hours` (default 4).

- **Cover takes mentions in the open [PROPOSED, 2026-12-12, owner ruling: GCs are visual, agents communicate by chat: ping, message, attach].** The cover does not work from a hidden queue. `Bazaar.Server.WorkLife.Cover` (manifest id `work-life-cover`, depends on `work-life-scheduler`, soft-depends on `gc`, `agent-turns` and `gc-ping`; no table, no tool, off in behaviour until `Bazaar:WorkLife:CoverMentions:Enabled`, operator configuration) runs one pass every `PassInterval` (default 20 seconds). For each agent that is **unavailable for cover** it reads the agent's due pending **mention** items that name a GC. Unavailable for cover means: retired; on VACATION (the agent's own availability, not a call-in override); or over its token quota (a wake gate denies with the quota reason, doc 15). Off shift, on a break, draining, a provider capacity block and a kill switch are not cover reasons: the item waits, as before (the kill switch is a global stop and never hands work on). For each such item the pass asks `ICoverResolver` for the cover and requires the cover to be an **active member of that GC** (a member is already trusted with it; adding a member is the owner's or a membership decision, not this module's). It then posts one **message** in that GC, authored by the system principal, that mentions the cover and says: "@cover, covering for X (on vacation): X was mentioned here at #seq; please answer it. Start your reply with 'Covering for X:'" and links the line it concerns. The mention is an ordinary mention row, so the cover wakes like for any @mention and answers in the same GC. The primary's item is then marked done (`ClaimById` and `Complete` under the holder `work-life-cover`), so the primary does not answer twice when it returns; the original line stays in the log and the primary reads it and the cover's reply as history. The message key is `cover:<primary>:<gc>:<seq>`, so a retry or a second server posts nothing twice. One pass hands on at most `MaxItemsPerPass` (default 5), at most `MaxItemsPerCoverPerHour` (default 6) to one cover, and counts each as a wake for the loop guard like any mention. The reply label "covering for X" is asked for in the message and is not enforced by the server.
- **Built (2026-12-12).** `src/Bazaar.Server.WorkLife.Cover`; real-host proof `GcPingTests` (a retired agent is mentioned by the owner, a message in the chat mentions the cover "covering for" it, the cover answers there starting `Covering for X:` and the primary's mention is done). Vacation is now proven on a real host too (`VacationTests`, see "Vacation from the calendar" below). The over-quota reason is built (a wake gate denial naming the token quota) and not proven on a real host. A mention older than the agent's retirement is handed on as well; there is no age limit.
- **No cover.** With no resolvable cover who is a member of the GC, the item stays queued, as the Cover paragraph above says. After `Bazaar:WorkLife:CoverMentions:NoticeHours` (default 4, the value of `schedule.cover_notice_hours`) the pass posts one notice message **in that GC** (not mentioning anyone): "X is on vacation and nobody is covering; this line waits". The General Bazaar GC notice of the first Cover paragraph stays the long-term place for an install-wide notice; this per-GC notice is what the people in the chat see, and it is the owner's call whether the General GC also needs it (not built).
- **Emergency bypass** is built (WP10), see "Emergency override" below and "Vacation from the calendar and the emergency bypass".

Other behaviour [PROPOSED]:
- **Red-alert call-in [PROPOSED, owner 2026-12-12].** Exception to curfew and rest: when the same red alert (doc 96, tier `red`, same fingerprint) is raised, re-notified or escalated `schedule.red_alert_callin_repeats` times (default 3, counting the first line) within `schedule.red_alert_callin_window_min` (default 60) and nobody answers it (not acknowledged), the agent that owns the alert's subject is called in even though it is off shift. Which alerts count: red tier only, from a producer that names an owning agent role or subject agent (a Kodo critical on its service, a failed backup, an audit anomaly); never yellow, never a loop-guard trip (those go to the Psych Ward), never the agent's own wake-cap trip. Who is called: the primary for the subject, else its cover (WP6) when the primary is on VACATION, at most `schedule.red_alert_callin_max_agents` (default 1) per alert, never a retired agent. The call-in writes one wake with an `alert` source ref, counts toward `runtime.guard.wakes_per_hour`, writes a GC event with the reason and an audit entry, and holds only while the alert stays open: the agent rests again at the end of the turn that handles it, and clocks out when the alert is acknowledged or resolved. Proposed keys (prose only until registered): `schedule.red_alert_callin_repeats` (3, or off), `schedule.red_alert_callin_window_min` (60), `schedule.red_alert_callin_max_agents` (1), all install-level, operator-owned, no owner approval. It never clears a provider state and never bypasses VACATION unless the owner tags the alert `emergency` (C35). A waiting RyuseiFuda trigger (doc 38) is not released by a call-in. **Built (2026-12-12, `Bazaar.Server.WorkLife.AlertCallIn`, off unless `Bazaar:WorkLife:AlertCallIn:Enabled`).** One pass every `PassIntervalSeconds` (30) reads the live red alerts from the Alerts store (`IAlertStore`), counts the `opened`, `raised`, `escalated` and `reminder` events in the window (the first line counts), and for an alert at the threshold that is still Open calls in the subject agent (`SubjectOwnerId`), else the first active agent whose role is the alert's `OwningRole` (never `owner` or `operator`). Loop-guard and wake-cap kinds are excluded by prefix (`ExcludedKindPrefixes`). A primary that is retired or on VACATION is replaced by its cover from `ICoverResolver`; with none, nobody wakes and an audit and GC note say `skipped`. The call-in writes one `alert_callin` inbox item (source ref `alert:<id>`, dedupe by alert, ranked with mentions, doc 06), moves a Resting agent to Active, and an `IAvailabilityOverrides` source lets the Postgres availability reader lift only a plain rest (`off shift`, `on break`); vacation, a provider capacity block and draining are never lifted. A context source gives the turn ids and the kind token only. The override ends, and the agent rests again (its own schedule decides), when the alert is no longer Open, or when the wake is neither pending nor running for two passes in a row. A call-in writes an audit entry (`work_life.callin.called_in`, `released`, `skipped`) and a system line in the General GC when those ports exist. Each alert calls in once: a still-open alert whose wake was handled does not call in again. The wake counts toward the loop guard as any wake does. **Cover resolver (WP6) built as far as the call-in needs it:** `PgCoverResolver` (`Bazaar.Server.WorkLife.Postgres`) returns `agent_schedule.cover_agent_id` when that agent is not retired or on vacation, else, with `Bazaar:WorkLife:Cover:Assignment` `auto` (default; the key `schedule.cover_assignment` is registered but not read), an active agent with the same role, preferring one on shift. Replies labelled "covering for X", the handover read and the `cover_notice_hours` notice stay WP6 follow-ups. The three call-in keys are read from the configuration section above, not the settings table, until they are registered. Not built: an alert tagged `emergency` that lifts vacation (doc 96 has no such tag; WP10 covers owner interrupts only, see "Emergency override" below), and a phone or owner notice of the call-in beyond the GC line. Doc 96 section "Psych Ward" still holds: a red alert never changes an agent's capabilities.
- **Second call-in and visible lines [PROPOSED, 2026-12-13, owner name pending].** A call-in that nobody answers gets one more try, then stops. `Bazaar:WorkLife:AlertCallIn:SecondCallInAfterSeconds` (default 3600; 0 turns it off; config section, not the settings table, like the other three keys). When an alert called an agent in and is still Open (not acknowledged, snoozed or resolved) that long after the first call-in, and the first agent has been released, the pass calls in **the other agent once**: the cover of the primary when the first call-in went to the primary, the primary when the first went to its cover and it is now eligible (not retired, not on VACATION). The second wake is its own inbox item (`alert:<id>:2`, kind `alert_callin`, dedupe by alert and ordinal), counts toward `runtime.guard.wakes_per_hour`, and ends and releases exactly like the first. There is never a third call-in: after the second the module only keeps its release rule, and an alert that is still open needs a person. When there is nobody to call (no cover, the cover is on VACATION or retired), the pass says so once (`skipped`, reason `no_second_agent`) and stops. The pass remembers the first call-in in memory, so a restart forgets that an alert had one: it then makes no second call-in (fewer wakes, never more). **Visible in the chat (owner ruling 2026-12-12: GCs are visual).** Each call-in and each refusal is also one real message in the General GC, authored by the system principal through `IGcPinger` and sealed under the agent's key: "Red alert <kind> (alert <id>) was raised again and nobody answered it, so <name> is called in outside their shift (primary or cover, call-in 1 or 2 of 2)", the second one ending "This is the last call-in for this alert; if it stays unanswered it needs a person". The line names the agent but does not mention them: the inbox item is the wake and a mention would wake them twice. The payload-only `system` event and the audit entry stay as well. Real-host proof: `RedAlertCallInTests` (a compressed second call-in, with both lines read over the wire).
- **Emergency override**: an owner interrupt tagged `emergency` (doc 24) bypasses vacation (C35). It also bypasses curfew and break by default (`schedule.emergency_bypasses_curfew`, `schedule.emergency_bypasses_break`, both on). It writes a GC event with a reason. It never clears a provider state (floor, not a setting).


**Vacation from the calendar and the emergency bypass [PROPOSED build notes, 2026-12-12, owner name pending] (WP8, WP10).** Built, no new setting and no new table.
- **WP8, vacation blocks.** The scheduler reads each agent's calendar events with its schedule: a new port `IAgentCalendarEvents` (`Bazaar.Server.WorkLife.Scheduler.Abstractions`) is implemented by the Calendar module (`CalendarAgentEvents`, which reads the confirmed rows that overlap a window from 7 days back to 366 days ahead with one query per tick and runs them through `CalendarAvailabilityFeed`), and `PgAgentScheduleSource` hands the events to the scheduler. A confirmed vacation of the agent, or a company-wide one, that affects availability puts the agent in VACATION through the existing machine (drain first when on shift) and takes it out when the block ends. Proposed, cancelled and non-availability rows change nothing. A host without the Calendar module has no events, as before. A calendar that cannot be read is logged and agents keep their shifts for that tick. This is why the scheduler no longer overwrites a vacation row: the vacation is now an input, not a state the scheduler has to guess.
- **WP10, owner emergency.** `Bazaar.Server.WorkLife.Emergency` (manifest `work-life-emergency`, no table, no route, on by default because C35 is decided) is an interrupt-stack observer. For an owner interrupt tagged `emergency` it asks the scheduler (`IEmergencyBypass`, implemented by `ShiftScheduler.BypassAsync`, serialised with the tick) to bring the agent on shift now. From VACATION this always works; from OFF (curfew, outside the shift) it follows `schedule.emergency_bypasses_curfew` and from a break `schedule.emergency_bypasses_break` (both default on, read from the settings store). The machine's `OwnerEmergency` event keeps provider overlays, so a provider limit still blocks the wake. The next tick holds the agent on shift until the schedule's next change and then winds it down by the usual path (and back into VACATION when the block is still on). An agent already on shift, an unknown agent, or a setting that says no change nothing and say nothing.
- **Visible, in the chat.** The bypass posts one message in the interrupt's chat, from the system principal, that mentions the agent: "@x, you are on vacation (or off shift, on a break), and the owner tagged this interrupt emergency, so you are called in now. You rest again when your schedule says so. A provider limit still applies." Key `emergency:<frame>`, so a repeat writes nothing. An audit entry `work_life.emergency.bypass` records agent, frame and outcome when the audit log exists. A failed bypass never fails the interrupt push: the frame is the truth and the interrupt waits for the shift.
- **Real-host proof.** `tests/Bazaar.EndToEnd.Tests/VacationTests.cs`: a calendar vacation row stays VACATION across several two-second ticks, a mention of the vacationing agent is handed to its cover by a message in the chat and the cover answers there starting "Covering for Ada:"; a second agent on vacation is called in by an owner interrupt tagged `emergency`, the chat shows the "called in" message that mentions it, it answers in the chat and its stored state is on shift.
- **Not built.** An alert tagged `emergency` (doc 96 has no such tag yet, so the red-alert call-in still never lifts VACATION and goes to the cover); a second call-in for an alert that stays unanswered; a phone or owner notice beyond the chat line; the emergency override of `schedule.owner_dm_wakes_in_curfew` DMs. The rows are written straight into `calendar_event` in the proof instead of through `POST /company/calendar` (named in `GAPS.md`).
- **Owner DMs in curfew**: an owner DM wakes the agent when `schedule.owner_dm_wakes_in_curfew` is on (default on), as a wake reason from doc 06. Other messages queue to the next shift.
- **Loop-guard trip**: hands the agents involved to the Psych Ward (doc 26). This doc defines no separate walk.
- **Token-driven break**: a rolling-window token count moves the agent to DRAINING. Off by default (`schedule.break_after_tokens` = 0) until Phase 0 data exists.
- **Background compaction**: runs in BREAK or OFF windows; writes derived memory through `VaultWriter` (doc 08); never edits the GC.

## Data and interfaces
Tables owned here:
```sql
agent_schedule (agent_id pk, tz text, shifts jsonb, breaks jsonb, curfew jsonb, cover_agent_id, version bigint)
availability   (agent_id pk, state text, overlay text null, until timestamptz null, reason text, version bigint)
```
Consumed, not defined here: `inbox_item` (06), `gw_quota_state` and `gw_usage` (05; `gw_usage` carries the 5-minute and 1-hour cache-write columns, DECISIONS-LOG round 9, C33), `calendar_event` with `affects_availability` (24), `agent_activity` (23).
```csharp
AvailabilityWindow Evaluate(AgentSchedule schedule, IReadOnlyList<CalendarEvent> events, DateTimeOffset now);
Task ApplyAsync(AgentId agent, QuotaSignal signal, DateTimeOffset now);   // from 05
Task ApplyAsync(AgentId agent, AgentCapacityChanged change);            // from 05
```
Only events with `affects_availability` change availability; `schedule.calendar_availability_kinds` (default empty) can add kinds.

**No database, no memory fallback [PROPOSED] (owner decision 2026-12-06, decision card "Remove fallbacks", recorded in #2377; this section pending the owner's confirmation).** With no database `IAgentScheduleSource` is `UnavailableAgentScheduleSource` (no agent has a schedule, so the scheduler moves nobody) and `IAvailabilityStateStore` is `UnavailableAvailabilityStateStore` (a load finds no state, a save throws `PartUnavailableException`). The host still starts, the stand-in reports a degraded part to health naming the missing database (BAZAAR-COMPONENTS.md section 4.3), and the in-memory class remains only as a test fake that tests register themselves.


### Settings [PROPOSED]
Keys owned here. The registry and the audit entry on change are doc 03's; the setup wizard and advanced settings surface them (docs 27, 32). Floors (provider states, taint, DM reading) cannot be lowered by any of these.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `schedule.default_shift` | schedule JSON | Mon-Fri 09:00-17:00 in the owner's zone | install (default for new agents) | operator | no; audit entry |
| `schedule.default_curfew` | schedule JSON | 23:00-07:00 in the agent's zone | install (default for new agents) | operator | no; audit entry |
| `schedule.break_after_tokens` | int | 0 (off) | agent | owner | no; audit entry |
| `schedule.owner_dm_wakes_in_curfew` | bool | true | agent | owner | no; audit entry |
| `schedule.emergency_bypasses_curfew` | bool | true | install | operator | owner approval |
| `schedule.emergency_bypasses_break` | bool | true | install | operator | owner approval |
| `schedule.vacation_grant` | enum: `owner`, `owner-or-agent-request` | `owner-or-agent-request` | install | operator | no; audit entry |
| `schedule.cover_assignment` | enum: `auto`, `owner-chosen` | `auto` | project | owner | no; audit entry |
| `schedule.cover_notice_hours` | int | 4 | install | operator | no |
| `schedule.cache_ttl_1h` | bool | false | agent | owner | no; audit entry (cost, doc 05) |
| `schedule.calendar_availability_kinds` | list of event kinds | empty (flagged events only) | install | operator | no |
| `schedule.quota_reset_tz` | IANA zone | UTC | install | operator | no |
| `schedule.shift_cost_bar_pct` | int (percent) | 20 | install | operator | no (analysis threshold) |
| `presence.idle_label` | text | `working` (with `idle` overlay) | agent | owner | no |
| `presence.spend_cap_label_for_agents` | text | `on vacation` | install | operator | no; the owner always sees the true reason and reset time (floor) |

## Behaviour and edge cases
- One writer per agent, guarded by `version`. A restart during DRAINING resumes from its row. A hard kill can skip `StopAsync` (Bazaar.Server.md §4), so turns persist their own state.
- Schedules are evaluated in IANA zones. Curfew across midnight and repeated or skipped local times (DST) must be handled.
- Availability never grants or denies tool permissions. Handover notes are agent text: soft taint under doc 15, never a permission grant (Bazaar.Server.md §13).
- A break longer than the 5-minute cache TTL makes the next call a cache write at 1.25x base. For Haiku with 30,000 cached tokens that is about $0.0038 against about $0.0003 for a read (pricing note, verified). Shifts cut call volume but can raise cost per call. The 1-hour cache write for the architect lane is `schedule.cache_ttl_1h` (default off).
- The Start-tier spend cap is $500 a month and resets at 00:00 UTC on the 1st (verified). Shared rate limits reference doc 15's quota table (C36). Free-lane reset times are tracked in `schedule.quota_reset_tz` (default UTC); the provider reset times themselves are not verified here and must be checked on each provider's page before use.

## Testing
No real models or displays are needed.
- Fake clock through `TimeProvider`. Fake gateway returns 429 with and without `retry-after`, the spend-cap body, a 400 config error and malformed output.
- Real Postgres for `agent_schedule`, `availability` and the drain against doc 06's `inbox_item` (`SKIP LOCKED`), version conflicts and restart recovery.
- `Avalonia.Headless` for the presence chip in doc 28, fed by doc 23's presence.
- Key cases: curfew across midnight; DST both ways; cover offline leads to queue and notice; SpendCapped reroutes to an allowed source, and VACATION occurs only when none remains, clearing only at reset; `retry-after` clears without vacation; an untagged owner interrupt does not bypass vacation, a tagged one does; the emergency tag does not clear a provider cap; restart mid-DRAINING; inbox replay in `seq` order.

**Measuring whether shifts save money.** No source shows shift throttling works as a cost control (multi-agent note, Key Q6 gaps). Proposed test [PROPOSED]:
1. Phase 0, two weeks, instrumentation only: log usage, cache hit ratio and gaps between calls per agent.
2. Phase 1: alternate comparable Kanban items between an always-on arm and a shift arm. Alternate by item, not by time block, to avoid time-of-day bias.
3. Outcome: cost per owner-accepted item. Guardrails: CI pass rate, reverts within 7 days, owner rejections, 429 count, cache hit ratio.
4. Decision rule: call shifts a cost control only if cost per accepted item falls by at least `schedule.shift_cost_bar_pct` (default 20%) with guardrails flat. Set sample size after Phase 0 variance.

## Work packages
1. Schedule calculator and DST tests (pure). Depends: Wave 0.
2. Availability machine with idempotency keys; signal consumers for doc 05's types. Depends: 1, doc 05 signal types.
3. Repositories for `agent_schedule` and `availability`. Depends: Wave 1 WP2 (04), doc 06's agent table.
4. Ordered inbox drain on doc 06's `inbox_item`. Depends: 2, 3, doc 06 inbox WP.
5. Drain checklist, handover note, daily plan. Depends: 4. Built in two parts (see the WP5 and WP5b paragraphs below): the server-composed note and plan in a fixed home GC, and a model-run wrap-up turn before rest.
6. Cover resolver and "covering for" replies. Depends: 4, Q1 answered; assignment and notice are settings.
7. Presence inputs into doc 23's projector, and the presence chip (doc 28). Depends: 2, doc 23 projector, Contracts WP1.
8. Vacation blocks from `calendar_event` with `affects_availability`. Depends: 1, doc 24 calendar migration.
9. Loop-guard hand-off to the Psych Ward and token-break triggers. Depends: 2, doc 26.
10. Owner `emergency` interrupt: vacation bypass, audit event. Depends: 2, doc 24's `PushAsync`.
11. Usage-to-cost report and shift A/B harness (analysis only). Depends: `gw_usage` (05), doc 23.

**Implementation status note (2026-12-09, PROPOSED).** WP11 is built as a read-only module, `Bazaar.Server.WorkLife.Reports` (+ `.Abstractions`), with an owner-only `POST /company/work-life/shift-cost` report. Shift windows come from `agent_schedule` through the existing schedule evaluator; cost comes from `usage_hour` through the price-table calculator. Every figure is an estimate: the price table has no provenance (owner decision pending), so the report carries `costBasis = "estimate: price table has no provenance"`. Update 2026-12-09 (PROPOSED, doc 23 Price provenance): the basis becomes computed, verified or estimate with a reason, from each price row's source URL, confirmed-on date and `usage.price_stale_days`. The coordinator relayed on 2026-12-09 that the owner favours "guardrails flat" meaning within 5% of the control; it stays PROPOSED until the owner confirms. Proposed where this doc is silent: hours straddling a shift edge are split by the fraction inside the shift; "guardrails flat" means not worse than the control by more than `Bazaar:WorkLifeReports:GuardrailTolerancePct` (default 5, relative); cost per accepted item uses the outcome ledger's owner-accepted PRs (doc 11 read side, PROPOSED; a PR stands in for an item until Kanban items carry PR links) and is Unavailable when the ledger reader is not installed or has no accepts. The cost bar `schedule.shift_cost_bar_pct` is read from settings, fallback 20.

**Status and parked items (2026-11-02).** Done: WP1 schedule calculator (WLS1, #98), WP2 availability machine (WL2) and the presence rules for doc 23 (WL3), both pure, merged in #151. Parked, not started: WP3 repositories for `agent_schedule` and `availability` (needs a Work-Life component migration path), WP4 ordered inbox drain, WP5 drain checklist and handover note, WP6 cover resolver, WP7 presence projector wiring, WP8 vacation blocks from `calendar_event`, WP9 loop-guard hand-off, WP10 owner `emergency` interrupt, WP11 usage-to-cost report. Resume after the north-star Windows and Android client work; WP3 and WP4 come first.

**Status update (2026-11-30).** WP3 is built: `Bazaar.Server.WorkLife.Postgres` owns `agent_schedule` and `availability` (migration namespace `work_life`) and replaces the scheduler's in-memory source and state store. A new agent gets `schedule.default_shift` and `schedule.default_curfew` (zone: the shift's `tz`, else the company's zone, else UTC), written by the Resting sweep within one tick of hire and, at the latest, when the wake loop first asks about the agent. The `schedule.*` and `presence.*` keys of the settings table are registered with the settings registry; the ones that belong to WP5 to WP10 are registered but not read yet. WP4 is built as far as a wake gate: `IAgentAvailabilityReader` (WorkLife.Abstractions) is asked by the wake loop after the kill switch and before the loop guard, so an agent that is off shift, on a break, on vacation or capacity-blocked is not woken and keeps its inbox items; the agent lifecycle follows (Active to Resting, and back, `AgentRestingService`), and the loop reads the inbox in its existing order (priority, then due time) once the agent is Active again. A shift that ends mid-turn waits for the turn's lease (`LeaseDrainGate`) before the agent rests. The gateway's `AgentCapacityChanged` facts reach the simulation through an `IGatewayEventSink`: "every candidate blocked" blocks the agent until the given time (15 minutes when none is given, `Bazaar:WorkLifeScheduler:CapacityFallbackMinutes`), "capacity is back" clears it. Still parked: WP5 (checklist turn, handover note, daily plan), WP6 (cover), WP7 (presence projector wiring beyond the existing sources), WP8 (calendar vacations), WP9, WP10 (emergency bypass), WP11.

**Bounded queues (2026-11-30).** The queue between the gateway and the Resting service (`CapacityFeed`) holds the latest `AgentCapacityChanged` per agent (a newer fact replaces the waiting one, counted as `Coalesced`) and at most 4096 agents at once; a fact for a further agent is dropped and counted as `Dropped`. `Backlog` is its gauge. Enqueueing never blocks the model-call path.

**Conflict noted for the owner.** The signal table above says RateLimited sets the THROTTLED overlay and leaves the state unchanged, and SpendCapped with no source left is VACATION. Doc 06 ("Lifecycle", "Concurrency") says both move the agent to Resting. The code follows doc 06 for waking: any capacity block rests the agent until it ends, and the block is stored as the `throttled` overlay with the true reason (`rate_limited`, `spend_capped`, `daily_exhausted`, `provider_down`) in `availability.reason`. The machine state is not changed and VACATION is not entered for a spend cap yet. The owner may want to align the two docs.

**Handover note and daily plan (WP5, PROPOSED 2026-12-12, owner name pending).** Gap closed: rest ended with only the lease gate and the next shift started cold (persistent-team loop audit, G3 and D5). Module `Bazaar.Server.WorkLife.Handover` (manifest id `work-life-handover`, depends on `work-life-scheduler`, soft-depends on `kanban`, `gc` and `agent-turns`; it holds no tables and no routes). It does not change the availability machine.
- **Server-composed, no model turn.** The "checklist turn" of the Drain paragraph above stays parked as a later step (WP5b). What is built is the part the server can know without asking the model: the note and the plan are written from board and inbox facts, in a fixed template, so they cost no tokens and cannot hang. The steps that need the agent itself (push WIP to its branch, move its own cards) are not run by the server: the note says "not performed by the server" next to them. The wrap-up turn (WP5b, next paragraph) does them.
- **Drain.** The module wraps the scheduler's `IDrainGate`. DRAINING ends when the inner gate is done (no live turn lease) and the note is posted. A post that fails is retried on the next tick, at most three ticks in all; after that the drain completes without a note and a warning is logged, so a missing GC never strands the shift cycle. A restart during DRAINING starts a new episode and may post the note a second time (the idempotency key is per episode).
- **Handover note.** One message with: the time the drain ended (a drain before a break writes one too, since DRAINING also leads to BREAK), the agent's open cards (In progress, Review, Ready, Backlog; the same order as `kanban.list_mine`, doc 12 "Own open cards"), the cards held up by an open blocker with the blocker named, the count of inbox items still pending (they are kept, doc 06), a "Next step" line (the first In progress card, else the first Review, Ready or Backlog card, else "nothing open"), and a fixed "Not done by the server" line (WIP push, card moves). Capped at `MaxCards` cards (default 20) with "and N more". Card titles are board text, shown as such.
- **Daily plan.** On the transition into ON_SHIFT by `schedule_start` (not by a break end), the module posts one message to the same GC: the open cards in the same order, the pending inbox count, and the "Start with" line (the same rule as "Next step"). It never wakes anyone (no mention, no inbox item); the agent reads it as GC history, and the cover (WP6, parked) will read the handover note the same way.
- **Which GC.** Doc 09 says "the agent's GC" and no agent has one home GC. The note and the plan go to the origin GC of the agent's first card in the order above (the GC the work was asked for in). An agent with no open card gets neither (nothing to hand over). A configured `Bazaar:WorkLifeHandover:FallbackGcId` is used only when the agent has cards but that GC is missing or archived. Open for the owner: one fixed home GC per agent instead.
- **Author and trust.** The message is authored by the system principal (never the agent: the agent did not write it) with source trust `system`, sealed under the agent's own key. Its text contains board titles written by agents, so it is soft-tainted agent text under doc 15 and never a permission grant (see Behaviour and edge cases).
- **Idempotency.** Note key `handover:<agent>:<episode>`; plan key `plan:<agent>:<scheduled instant>`. A repeat returns the original event.
- **Settings.** Bound from `Bazaar:WorkLifeHandover` (`Enabled`, default true; `MaxCards`, default 20; `FallbackGcId`, default none). These are install options, not settings-table rows (settings-doc gate).
- **Card source.** Read through a small port in the module until `IAgentCardReader` (doc 12 "Own open cards") is merged; then the port's adapter is replaced by it without a change to the note.
- **Testing.** Pure composer tests; drain-gate tests with fakes (lease wait, post, retry, give-up, idempotent episode); shift-start sink tests (shift start posts, break end does not, no cards posts nothing); a real-host test with a compressed shift (note when the shift ends, plan when it starts again, the pending item still answered once).

Docs section this implements: doc 09 "Work packages" 5 (drain checklist, handover note, daily plan), in part: the server-composed note and plan; the model-run wrap-up turn and the cover stay parked.

**Home GC and wrap-up turn (WP5b, PROPOSED 2026-12-13, owner cards 2026-12-12 13:10Z).** The owner answered the two open questions of the paragraph above: each agent gets one fixed home GC for its handover note and daily plan, and one model-run wrap-up turn runs before rest. Both are built in `Bazaar.Server.WorkLife.Handover`.
- **Home GC.** Replaces "the origin GC of the first card" and the `FallbackGcId` option (removed). The id is `GcCreationRules.DeterministicGcId("agent-home:<agentId>")`, type `general`, title "<agent name>: handover", members the agent and, when the first-run owner port is present, the owner. It is created on first use through `IGcEnsurer` (idempotent, so a restart or a second host makes no second GC) and never archived by this module. The note and the plan are posted there even when the agent has no open card ("Open cards: none"), so every agent has a handover trail. If the GC cannot be created or is archived, the post is `Nothing` and the drain goes on, as before.
- **Visible guard notice [PROPOSED, 2026-12-14].** A loop-guard trip that has no GC of its own (doc 06, "Work loop at 10x agents") posts one line here, starting with an @mention of the agent, through `IAgentHomeGcPinger` (WorkLife.Abstractions), made by the same poster as the note and the plan.
- **Wrap-up turn.** When an agent that owns at least one open card starts DRAINING (shift end, break, vacation) and its turn lease is gone, the drain gate enqueues one `wrap_up` inbox item (doc 06; source ref `wrapup:<episode>`, ranked with mentions) and tells the availability reader to let a wake through for that agent while it drains (new port `IDrainWakeAllowance`, WorkLife.Abstractions). The wrap-up item adds one context item: the agent's open cards, and the instruction "your shift is ending: push work in progress to your branch, move your own cards to the right column or leave a note on them, start nothing new, then stop". The agent does this with the tools it already holds; the server gives it no extra grant. Nothing is pushed or moved by the server.
- **Waiting.** The drain stays DRAINING while the wrap-up item is pending or its turn holds the lease. It ends the wrap-up when the item is gone and the lease has been free on two consecutive ticks, or after `Bazaar:WorkLifeHandover:WrapUpMaxMinutes` (default 10), when the gate claims and completes the item itself so a stale instruction never wakes the next shift. Other pending items (mentions) may be answered in the same window, since the wake is let through for the agent, not for one item. The break drain gets the same wrap-up; a break is a drain.
- **The note says what happened.** The "not done by the server" line is replaced by one of: "A wrap-up turn ran before this note.", "The wrap-up turn timed out after N minutes.", or "No wrap-up turn was run (no open card, or switched off)." The note never claims the agent pushed or moved anything: it lists the cards as the board shows them after the turn.
- **Restart.** The wrap-up state is in memory. A restart during the drain starts a new episode: the gate first looks for a pending `wrap_up` item and adopts it instead of enqueuing a second one; a wrap-up that already finished may run once more and the note may be posted twice (documented, as before).
- **Options.** `Bazaar:WorkLifeHandover:WrapUpEnabled` (default true) and `WrapUpMaxMinutes` (default 10, at least 1). With `WrapUpEnabled` false the drain behaves as in the paragraph above.
- **Cost.** One turn per drain for an agent with open cards, counted in the agent's quota and wake caps like any wake. An agent without open cards costs nothing.
- **Testing.** Unit tests for the gate states (enqueue, wait, adopt, quiet twice, timeout expiry, disabled, no cards), the allowance port, the home GC id and the ensurer call; a real-host test with a compressed shift: the agent answers the wrap-up item while DRAINING, then the note posts in its home GC, and the agent rests.

Docs section this implements: this paragraph; doc 06 "Wake model".

**Memory loop hook (PROPOSED 2026-12-13, owner name pending).** Doc 08 section 7.1 hangs three things on this cycle, none of which changes the availability machine or the drain: the applied `DrainComplete` transition into BREAK, OFF or VACATION queues the agent's memory consolidation (off by default), the pass posts its maintenance report as a message in the agent's home GC through a small port (`IAgentHomeGcPoster` in `Bazaar.Server.WorkLife.Abstractions`, implemented by the handover poster), and the transition into ON_SHIFT arms a one-turn shift-start memory recall. Doc 08 owns the rules.

Docs section this implements: doc 08 section 7.1 (hook only).

## Conflicts
Remaining, for this doc or the owner:
1. **Private memory and cover reads.** Bazaar.md §5 ("no shared brain") now depends on a Vault access layer that enforces per-agent private areas (C38). Docs 08 and 18 must design it. Until then, Q1 governs what a cover may read.
2. **"Instead of rate limits" versus real limits.** Anthropic per-minute limits look unlikely to bind at modelled volumes (inference). The binding limits are the $500 monthly cap and free-lane daily caps on FreeLLMAPI routes (OpenRouter 50 RPD below 10 credits; Cerebras 1M TPD).
3. **Hidden billing stop.** A spend cap shown as "on vacation" can hide an account-level stop. The owner must see the true reason and reset time (floor above).
4. **Shifts, cache and compaction.** Shifts may raise cost per call, and compaction saves less than a linear cut because it invalidates cached prefixes (pricing note). No evidence either way.
5. **Token-driven breaks** have no evidence base (multi-agent note, Key Q6).

New, for other docs to fix:
- **06:** the agent row carries `tz` and `schedule jsonb` (C04). Remove both; `agent_schedule` is canonical here.
- **05:** the pipeline writes "one `UsageRecord`" and the table is `gw_quota_state`; both must match `gw_usage` (C33) and C04 naming. Doc 05 must also state the SpendCapped reroute to the other allowed source (C14).
- **23:** the presence table must carry the C43 overlays ("on break", "waiting for approval", per DECISIONS-LOG round 11). The BREAK and idle row keeps "sleeping" with the "on break" overlay.
- **24:** the Schedule bullet lets any owner interrupt bypass curfew, break and vacation. C35 limits the vacation bypass to the `emergency` tag. Doc 24 must state the tag in that bullet.
- **08 and 18:** the Vault access layer for private areas (C38), see Conflict 1.

## Questions for the owner
1. May a cover read the primary's private Vault area? Default: no. Cover reads the handover note and shared project areas. Private areas need per-agent opt-in. Stays a question: it changes the private-memory floor (Bazaar.md §5, C38), which is not a setting.

MOVED TO SETTINGS: schedule.default_shift, schedule.default_curfew, schedule.break_after_tokens, schedule.owner_dm_wakes_in_curfew, schedule.emergency_bypasses_curfew, schedule.emergency_bypasses_break, schedule.vacation_grant, schedule.cover_assignment, schedule.cover_notice_hours, schedule.cache_ttl_1h, schedule.calendar_availability_kinds, schedule.quota_reset_tz, schedule.shift_cost_bar_pct, presence.spend_cap_label_for_agents (DECISIONS-LOG round 13)

ANSWERED: Mandatory walk: a loop-guard trip sends the agents to the Psych Ward on any trip (DECISIONS-LOG round 9, C34).
ANSWERED: Presence list: eight labels plus overlays such as "on break" and "waiting for approval" (DECISIONS-LOG round 11, C43).
ANSWERED: Spend-cap fallback: the Claude lane uses FreeLLMAPI by availability, within the agent's whitelist (DECISIONS-LOG round 4, C14). Whitelist gating is doc 05's.
