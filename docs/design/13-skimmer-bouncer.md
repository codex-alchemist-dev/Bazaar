# Skimmer Bouncer

Status: RECONCILED with DECISIONS-LOG (2026-10-25), cross-doc pass done · Owner questions: 7
Depends on: 01-gc-data-model.md (GC message log and versions), 04-postgres-schema-and-migrations.md (NOTIFY, migrations), 05-model-gateway.md (gateway, model policy, ModelEvent seam), 06-agent-runtime.md (wake reasons, `inbox_item`, loop guards), 09-work-life-simulation.md (shifts, curfew, availability), 15-security-taint-and-approvals.md (reader sessions, taint, quota table) · Used by: 28-windows-client.md (what-changed dashboard), 29-android-client.md (wake-ups), 26-fun-systems.md (Lucky wake path)

## Purpose
A cheap server-side gatekeeper that reads each GC message an agent belongs to and decides whether it wakes the agent's turn now or waits in that agent's digest. It never hides a message from the record, other agents or the owner, and it never drops an inbox item.

## Decided inputs
- GCs are append-only and never purged; gating must not change the record. (01; C09)
- GCs are the coordination system; each agent has its own timezone and Work-Life schedule. (Bazaar.md §2, §4; 09)
- Per-agent model whitelists, enforced by Bazaar.Server's own gateway. Claude lane: API key plus FreeLLMAPI free tokens by availability; Pro/Max logins never route. (05; C14)
- Wake reasons and the single `inbox_item` table belong to 06; one digest, one cadence. (06; C04, C08)
- An unmentioned message may wake an agent immediately when the Skimmer scores it high, under a cap; the scored wake ships only after the shadow gates. (C08)
- Taint: external content taints hard, agent text softly; Tier 2 gates on hard taint. Reader sessions are a v1 primitive in 15. (15; C06, C18)
- Shared limits sit in 15's quota table; the scored-wake cap is 13's own limit. (C36)
- Personal fields are per-person encrypted payloads; erasure destroys the key. (01, 04; C01)
- No NPU on the server or clients for this gate (17; C17). Skimmer is v1 scope; its miss rate is measured first (Bazaar.md §4).
- Configurability rule: plain values and policy choices are settings with safe defaults; security floors are never loosened by a setting. (DECISIONS-LOG round 13)

## Design
Placement [PROPOSED]:
1. **Append first.** A message commits to the GC log with a Postgres NOTIFY (C07). The gate never blocks a write.
2. **Fan-out.** One consumer per agent reads `gc_message` rows in seq order.
3. **Rules stage** (synchronous, deterministic). Its result is final for the rules below.
4. **Scoring stage** (async) for the remainder, against the agent's subscriptions, through a reader session and the gateway. Call unit: see question 2.
5. **Record** every decision in `wake_decisions`. **Wake** creates or promotes an `inbox_item` with `due_at` = now and the wake reason from 06. **Defer** enqueues a `gc_digest` item due at the digest time.

| Path | Rule [PROPOSED] | Bypasses scorer | Action |
|---|---|---|---|
| mention | @mention of the agent or its handle | yes | wake (`@mention or DM`) |
| dm | Two-member GC with the agent | yes | wake while `skimmer.dm_always_wakes` is true |
| critical | Blocked, review requested, decision called, owner message | yes | wake |
| quarantine | Sender quarantined (22) | n/a | defer, tagged |
| scored | Relevance at or above `skimmer.threshold_bp` for a subscription (GC, tag, path, Kanban card) | no | promote early, wake reason `Skimmer-promoted` (06), under cap |
| default | Anything else | no | defer |

- **Scored cap:** `skimmer.scored_wake_cap_per_hour` (default 20) scored wakes per agent per hour. Mention-class wakes are exempt while `skimmer.mention_exempt_from_scored_cap` is true (default). Loop guards (06) cover ping-pong; a trip sends the agents involved to the Psych Ward (26; C34).
- **Modes:** `off` (every message wakes), `shadow` (decisions recorded, delivery unchanged), `defer` (enforced). New agents start in `shadow` (`skimmer.mode`). Promotion from `shadow` is gated by the measurements below.
- **Interrupts** (owner interrupts, build-broken, security events) use 24's push contract and do not pass through this gate (C35).
- **Availability** (shifts, curfew, vacation) is read from 09, which owns it. A forced wake in curfew needs `skimmer.forced_wake_in_curfew` (default false).

**Digest** [PROPOSED]: one `gc_digest` kind on 06's `inbox_item`. Payload: `gc_id`, `seq`, `category`, `reason`. Cadence is 06's single cadence; scored promotions are immediate. Pending items join the next turn. The digest holds no message text by default: `skimmer.digest_quote_mode` = `reference` reads the quoted excerpt from the message at display time and marks it untrusted, so erasure needs no second copy. The alternative `encrypted_excerpt` copies the excerpt under the message's per-person key. Needs counsel: it changes erasure exposure.

**Shadow gate (built)**: `Bazaar.Server.Skimmer.Shadow` holds `ShadowGate`, which runs the rules stage and one batched scorer call for the unmatched agents, then returns `GateDecision` records with `Shadow = true`. It holds no inbox writer, so it cannot wake or enqueue anything; a scored wake means "would promote". Mode `off` returns no records, mode `defer` is refused until the gates pass. A scorer timeout, error or missing result falls back to the rules and the item stays deferred, recorded with path `scorer_failed`. `ShadowMetrics.Compute` turns labelled shadow decisions into precision of would-promotes, miss rate, a 95% upper bound on the miss rate (3/n for zero misses, the exact one-sided binomial bound otherwise; see "Measurement"), and the ready flag against `skimmer.promotion_min_labels` and `skimmer.promotion_max_miss_bound_bp`. The owner still approves any change of mode (question 4).

**Shadow consumer and scorer (built)**: `ShadowConsumer` is the per-agent consumer. It reads messages in seq order from `IShadowMessageSource`, decides each through `ShadowGate`, and records to `wake_decisions` through `IShadowDecisionStore` (cursor = highest recorded seq, so restart re-decides missed seqs and a duplicate is a no-op). Above `skimmer.queue_depth_limit` pending messages it uses the rules only. The per-agent consumer scores one agent per call, so the batched call across agents is not used yet; re-model the cost from shadow data (question 2). `GatewayRelevanceScorer` is the real `IRelevanceScorer`: one gateway call with no tools, closed-schema parse, and a throw on any failure so the gate falls back to the rules.

**GC side (built, `Bazaar.Server.Gc.Skimmer`)**: `PgShadowMessageSource` is the real `IShadowMessageSource` over the GC log. It reads `message` events after a seq in seq order, opens first-version text through `IGcMessageTextSource`, and builds the facts per agent: a mention is a `gc_mention` row naming the agent (the validated registry; the agent's id counts as one of its handles), a DM is a `dm` GC the agent is an active member of, an owner message is by author kind. `SenderQuarantined` comes from the GC quarantine data (a message with `source_trust = 'quarantined'`, or one a `quarantine` event targets): the message is still read so the rules stage records a `quarantine` defer, but its text is never opened. `IsCritical` comes from the optional `IShadowCriticalSource` port; the Postgres source answers true for a message that replies to a `council.open` event naming the agent as an eligible voter ("decision called"), and an unregistered or failing port means not critical. Blocked and review-requested signals belong to the Kanban and GitHub modules and are not wired yet [PROPOSED, 2026-11-30], which only lowers measured recall while in shadow mode. `GcShadowConsumerHost` is the hosted service: a GC notification queues its GC, one worker runs the `ShadowConsumer` for every agent that is an active member (bursts coalesce, the consumer reads from its cursor), and a listener reconnect queues every GC an agent belongs to. A failed pass is logged and retried by the next notification. Settings come from `GcShadowConsumerOptions` (mode, `skimmer.queue_depth_limit`, batch size).

**Host wiring (built)**: two components, both off by default because the scorer spends model tokens. `skimmer` (`Bazaar.Server.Skimmer`) registers the gate, scorer, store and consumer; `gc-skimmer` (`Bazaar.Server.Gc.Skimmer`, depends on `skimmer` and `gc`) adds the message source and the hosted consumers. Operator settings live under `Bazaar:Skimmer`: `Mode` (`shadow`, `off`), `ThresholdBp` (7000), `ScorerModel` (`anthropic-direct:claude-haiku-5-5`), `ScorerTimeoutMs` (5000), `DmAlwaysWakes` (true), `QueueDepthLimit` (200), `BatchSize` (50); the settings registry replaces these keys later. On start the `skimmer` component writes the `gatekeeper` policy subject (doc 05) with exactly the scorer model through `IGatekeeperPolicySeed`; the host adapter never overwrites a row an operator edited. The agent directory is every active agent, with its name and id as mention handles and `gate_config.subscriptions` as its scoring profile.

**Promotion path and scored cap (built, PROPOSED, 2026-11-30, owner pending).** The live half sits beside the shadow half and cannot start by accident. `PromotionGuard` allows live promotion only when all three hold: `skimmer.mode` is `defer` (the owner's approved change of mode, question 4), an `IPromotionSink` that can write wakes is registered, and the promotion-gate report says `ReadyForPromotion`. With mode `shadow` or `off` the report is not even read, and any missing part, failure or unready report means "not allowed" (fail closed). A `defer` setting the guard does not allow runs the shadow pass, so measurement continues. `PromotionConsumer` runs the same read, rules and score loop as `ShadowConsumer` (the gate still computes the raw verdict as a shadow decision), then `PromotionPolicy` decides what is allowed, then the wake is written through `IPromotionSink` (`InboxPromotionSink` in `Bazaar.Server.Gc.Skimmer`, only through `IInboxStore`: kind `mention` for a mention or DM, `skimmer_promoted` for the rest [PROPOSED], due now, ids only), and only then is the decision recorded with `shadow = false`. A failed wake write leaves the cursor in place, so the message is decided again and a repeated wake is an inbox no-op. A wake the policy refuses becomes a defer and stays in the digest; the policy never turns a defer into a wake. **Scored cap:** `skimmer.scored_wake_cap_per_hour` (default 20) counts live scored wakes per agent over the trailing hour, from `wake_decisions` rows with `shadow = false` (`IScoredWakeLedger`, so it survives a restart). Over the cap the decision is a defer that keeps its path `scored` and its score. A cap of zero or less allows no scored wake. A missing or failing ledger defers (the cap cannot be counted). Mention, DM and critical wakes are exempt while `skimmer.mention_exempt_from_scored_cap` is true; when it is false they count toward the same cap and defer over it, which loses nothing because the GC send path writes the mention row itself. The key `skimmer.scored_wake_cap_per_hour` is not in the settings registry yet (doc 06 and doc 15 name the same cap differently, DECISIONS-LOG round 13 follow-up), so it comes from `Bazaar:Skimmer:ScoredWakeCapPerHour`; the exemption key is read per agent from the registry, falling back to its default.

**Outage policy (built, PROPOSED, 2026-11-30, owner pending).** A failed scorer call is recorded as path `scorer_failed`, a defer, as before. The live policy adds `skimmer.outage_policy` (install, read from the registry; an unreadable value is `rules_only`). With `rules_only` (the default) nothing changes however long the outage lasts. With `wake_all`, a `scorer_failed` decision becomes a wake (reason `Outage`, inbox kind `skimmer_promoted`, path stays `scorer_failed`, `shadow = false`) only when the scorer is in a full outage. The doc does not define "full outage"; `ScorerOutageMonitor` defines it as N failed calls in a row, N = `Bazaar:Skimmer:OutageFailureThreshold` (default 3, PROPOSED), ended by one good call, held in memory (after a restart the scorer must fail N times again, the safe direction). A single failure is never an outage. The outage wake is not a scored wake, so the scored cap does not apply to it; it never reaches a quarantined message (the rules stage defers those first) and, like every live path, it needs mode `defer` and a passing guard, so it cannot wake anything under the default settings. Wake-all is costlier, which is why the registry key already asks the owner's approval for that value.

**Curfew override (built, PROPOSED, 2026-11-30, owner pending).** Doc 09 owns availability; the Skimmer only asks whether the agent is in curfew (`IAgentCurfewProbe`; `ScheduleCurfewProbe` in `Bazaar.Server.Gc.Skimmer` evaluates the schedules of `IAgentScheduleSource` with doc 09's `ScheduleEvaluator`, so both agree on what a curfew is, cached 30 s). A wake the Skimmer starts on its own (scored, outage, and the forced wake) is not written for an agent in curfew while `skimmer.forced_wake_in_curfew` is false (the default, read per agent). The agent must be known to be outside its curfew: in curfew, no probe, no readable schedule, or a failing probe all count as curfew (fail closed), and the item stays in the digest for the next shift. A mention, DM or critical wake is not a Skimmer-started wake and is left to doc 06 and doc 09 (`schedule.owner_dm_wakes_in_curfew`, "other messages queue to the next shift"). With the setting true the wake is written, but doc 09's wake loop still refuses to start a turn for an agent that is Resting, and its emergency bypass (doc 09 WP10) is not built, so the setting alone does not make an agent run in curfew yet; that bypass must name the Skimmer-promoted reason when it lands.

**Forced wake (built, PROPOSED, 2026-11-30, owner pending).** `ForcedWakeSweeper` (`Bazaar.Server.Skimmer`) and its timer `ForcedWakeHost` (`Bazaar.Server.Gc.Skimmer.Postgres`, `Bazaar:Skimmer:ForcedWakeSweepSeconds`, default 60) apply "an item pending `skimmer.forced_wake_after_minutes` forces a wake". Pending means a `gc_digest` inbox row still in state `pending` whose `created_at` is at least `skimmer.forced_wake_after_minutes` old (install setting, default 60; an unreadable value is 60). `PgOverdueDigestSource` only reads `inbox_item`; the wake is written through `IInboxStore` as one due-now `skimmer_promoted` row for the same (agent, GC, seq), so the inbox's unique key makes a second forced wake impossible, and the source skips an item that already has a `skimmer_promoted` row (a scored promotion counts). A forced wake is not a scored wake: it needs no score and does not use the scored cap. It honours the curfew rule above, skipping an agent in curfew (the agent is excluded for the rest of the sweep so it cannot starve the others, and its items are forced on a later sweep). The sweep runs only while `PromotionGuard` allows live promotion; with mode `shadow` or `off` it neither reads nor writes anything. A forced wake is not a `wake_decisions` row (the decision key allows one row per message), so the inbox row is its audit trail. Doc 06 puts the digest at every 2 simulated working hours, which is longer than the default 60-minute forced wake, so with both defaults every deferred digest item is woken at 60 minutes. That follows the text of both docs and is listed as a spec question for the owner.

**Feedback** [PROPOSED]: agent tools `flag_missed(seq)` and `flag_false_wake(seq)` write `gate_labels` with source `agent_flag`. Reasons are stored, never forwarded. Flags never change thresholds automatically.

## Cost
The call unit is open. Figures are arithmetic on the research note's formula (about 13,500 messages a month, six agents), not measurements.

| Unit | Calls per month | Tokens per call | Cost (note's formula) |
|---|---|---|---|
| Per (message, agent) | about 81,000 | about 1,000 | about $10.13 |
| One batched call per message, all subscribing agents | about 13,500 | about 3,000 | about $4.39 |

The batched unit [PROPOSED default] returns one closed result per agent in the same call. Shadow mode scores every pair before any promotion, so v1 pays full scoring cost regardless of promotion. FreeLLMAPI free tokens may change the figures; that is unmeasured.

## Alternatives
| Option | Strength | Weakness |
|---|---|---|
| Mention-only plus digest | No model risk | Misses unmentioned relevant work |
| Rules (keywords, paths, tags) | Deterministic | Brittle wording |
| Hosted Haiku 5.5 scorer | Best judgement | GC text sent to a vendor |
| Hosted Gemini 2.5 Flash-Lite | Cheap | Free tiers may use prompts |
| Small CPU model (Qwen3 0.6B to 1.7B, Gemma 4 E2B) | No vendor | Latency and accuracy unmeasured |

Recommendation [PROPOSED]: rules plus digest first. Add the scorer only after shadow data exists.

## Data and interfaces
```
gate_config(agent_id PK, mode, threshold, scored_wake_cap_per_hour, subscriptions jsonb)
wake_decisions(id, gc_id, seq, agent_id, path, decision, shadow, score_bp, category,
               model_id, prompt_version, created_at, UNIQUE(gc_id, seq, agent_id, prompt_version))
gate_labels(id, decision_id, label, source, labeller, created_at)
gate_run_override(run_id, agent_id, expires_at, max_wakes, wakes_used, PK(run_id, agent_id))  -- [PROPOSED] alternative to 06's brainstorm reason, question 7
```

Table ownership (C04, C16): this doc owns the four tables above. `inbox_item` and its wake reasons belong to 06. The former `digest_items` table is removed. Doc 06 must add a unique key on (agent_id, gc_id, seq, kind) so duplicate enqueues are idempotent. `digest_minutes` is removed from `gate_config`; cadence is 06's.

### Settings
Owned here (keys prefixed `skimmer.`); doc 03's registry holds the types and audit. Changes are written to `audit_log` (15). Settings may tighten security floors, never loosen them. The agent cannot change its own gate settings.

| Key | Type | Default | Scope | Who may change | Change needs approval? |
|---|---|---|---|---|---|
| `skimmer.mode` | enum: off, shadow, defer | shadow | agent | operator | yes (doc 15 tier; approver per question 4) |
| `skimmer.threshold_bp` | int 0 to 10000 | 7000 [PROPOSED] | agent | operator | yes |
| `skimmer.scored_wake_cap_per_hour` | int | 20 | agent | operator | yes |
| `skimmer.mention_exempt_from_scored_cap` | bool | true | agent | operator | yes |
| `skimmer.dm_always_wakes` | bool | true | agent | operator | yes |
| `skimmer.scorer_model` | gateway model id | claude-haiku-5-5 | install | operator | yes; needs counsel (GC text leaves the install; free pools may train on prompts) |
| `skimmer.scorer_timeout_ms` | int | 5000 | install | operator | no |
| `skimmer.forced_wake_after_minutes` | int | 60 | install | operator | yes |
| `skimmer.outage_policy` | enum: rules_only, wake_all | rules_only | install | operator | yes (wake_all is costlier) |
| `skimmer.queue_depth_limit` | int | 200 [PROPOSED] | install | operator | no |
| `skimmer.promotion_min_labels` | int | 150 | install | operator | yes |
| `skimmer.promotion_max_miss_bound_bp` | int | 200 | install | operator | yes |
| `skimmer.digest_quote_mode` | enum: reference, encrypted_excerpt | reference | install | operator | yes; needs counsel (erasure exposure) |
| `skimmer.forced_wake_in_curfew` | bool | false | agent | operator | yes |
| `skimmer.wake_decisions_retention_days` | int | 0 (keep forever) [PROPOSED] | install | operator | no |
| `skimmer.gate_labels_retention_days` | int | 0 (keep forever) [PROPOSED] | install | operator | no |
| `lucky.run_minutes` | int | 20 | install | operator | no (owned by 26; listed for the override alternative) |
| `lucky.max_ideas` | int | 5 | install | operator | no (owned by 26) |

```csharp
public interface IWakeGate {
    ValueTask<WakeDecision> DecideAsync(GcMessageRef msg, GateConfig agent, CancellationToken ct);
}
public interface IRelevanceScorer {
    // Calls through 05's ModelEvent seam (C29); one or many agents per request.
    Task<IReadOnlyList<RelevanceResult>> ScoreAsync(ScoreRequest request, CancellationToken ct);
}
public sealed record ScoreRequest(GcMessageRef Message, IReadOnlyList<AgentProfile> Agents);
public sealed record RelevanceResult(AgentId Agent, Category Category, int ScoreBasisPoints);
public enum Category { Question, Review, Blocked, Decision, Chat, Other }
```
Scorer output is a closed object per agent, e.g. `{"agent":"…","category":"question","relevance_bp":7200}`. Any extra key or out-of-enum value is a parse failure and takes the fallback path.

## Behaviour and edge cases
- **Invariant:** every (message, member agent) pair is delivered, or sits as an undelivered `gc_digest` item, until delivered. Nothing is dropped.
- **Ordering:** within one GC, a wake delivers pending items in seq order. Across GCs, 06's priority applies (question 3).
- **Idempotency:** keyed by (gc, seq, agent, prompt version); a duplicate NOTIFY makes no second wake.
- **Edits:** a new `gc_message_version` (C09). Re-decide only if the edit adds a mention, DM target or critical category.
- **Concurrency:** one consumer per agent; bounded queue; above `skimmer.queue_depth_limit`, rules only. The GC queue of the shadow host is bounded too (`Bazaar:Skimmer:MaxPendingGcs`, default 4096 distinct GCs, deduped). A GC that finds it full is counted (`Dropped`, gauge `Backlog`) and re-queued by a paged overflow sweep once there is room, so a flood delays a pass and never loses one.
- **Failure:** the scorer times out after `skimmer.scorer_timeout_ms`, or errors, fails to parse, or the gateway is down: rules stand, unmatched items stay in the digest, and an item pending `skimmer.forced_wake_after_minutes` forces a wake. During a full outage, `skimmer.outage_policy` decides whether everything wakes instead.
- **Scored cap and runs:** the cap in the table applies. A Lucky run (26) wakes through 06's `brainstorm` reason by default and does not use the scored cap. Only if question 7 picks the alternative does a live `gate_run_override` row exempt that agent for the run, up to `max_wakes`. Either way the override never bypasses the record or the invariant.
- **Restart:** `gc_message` is the source of truth; missed seqs are re-decided on startup.
- **Privacy:** a hosted scorer sends GC text to a third party, and free pools may use prompts. Needs counsel on multi-person installs (research, not advice).

## Security
The scorer is a reader session (15; C18): no tools, no Soul, no memory, no secrets. Message text sits in a delimited data block. Output is a closed schema, and no free text reaches an agent. An injection can delay or force a wake, bounded by the cap (mentions exempt while the setting is true), but cannot drop a message or change config. The gate is **not** a security control: the woken agent still reads raw untrusted text, so 15's taint rules apply in full.

## Testing
- **Unit (xUnit v3):** mention beats a 0.0 score; parser rejects extra keys and bad enums; threshold edges; cap; fallback on timeout, exception and parse failure; promotion sets `due_at` to now; settings defaults match the table.
- **Property:** every pair ends delivered or as an undelivered digest item.
- **Postgres (real fixture):** duplicate NOTIFY idempotent; enqueue unique key; digest seq order; edit rules; after key destruction (C01) a digest entry shows an erased placeholder.
- **Replay and adversarial (CI):** sanitized fixtures with a scripted `FakeScorer`, which is a scripted ModelEvent source behind `IRelevanceScorer` (seam from 05, doc 34). The real adapter is tested through the same ModelEvent seam. Injection cases: mention still wakes; config unchanged. Real transcripts stay in the private repo.
- **Live eval (offline) and Avalonia.Headless:** miss, false-wake and cost per unit on labelled data; digest list and deferred badge.

**Measurement.** Labels come from owner review, agent flags and outcomes (the agent replied to or acted on the message in the window). A **miss** is should-wake, deferred, and attended after 60 minutes or never. A **false wake** is should-defer, woken. With zero misses in n should-wake labels, the 95% upper bound is about 3/n: 150 labels give 2%, 300 give 1%. Promotion of the scored path [PROPOSED]: zero shadow misses for mention, DM and critical (fixed); the scored categories must meet `skimmer.promotion_max_miss_bound_bp` (default 2%) on at least `skimmer.promotion_min_labels` (default 150). The scored wake ships only after these gates pass (C08).

**Measurement wiring [PROPOSED, 2026-11-30].** `OwnerReviewService` writes `owner_review` labels `should_wake` or `should_defer` (the owner may label a correct decision, which gives the miss rate its denominator); agent flags (`missed`, `false_wake`) stay errors-only. `IShadowLabelSource` returns each shadow decision with its strongest label (owner review, then outcome, then agent flag; newest within a source), and `ShadowMetricsReport` computes `ShadowMetrics` with `skimmer.promotion_min_labels` and `skimmer.promotion_max_miss_bound_bp`. The report is advice only. **Outcome labels and scorer failures [PROPOSED, 2026-11-30].** `OutcomeLabelService` writes one `outcome` label per shadow decision once its 60-minute window has closed: `should_wake` when the agent posted in the same GC inside the window, else `should_defer`. `GcShadowConsumerHost` calls it after each pass, through `IShadowOutcomeSource`; without the label store it writes nothing. Acting without a reply is not in the GC log, so it needs the turn log and is not counted yet. A scorer timeout, error, bad output or missing result is stored with path `scorer_failed` (migration `skimmer/0001`), always a defer with no score, so an outage is not mistaken for a low score (`default`).

**Live measurement and bound arithmetic [PROPOSED, 2026-12-12].** `LiveShadowMeasurementTests` (env-gated) runs the real gate, prompt and parser against any OpenAI-compatible model over a labelled corpus and prints `ShadowMetrics`. First run, a 3B local stand-in on synthetic labels (`reports/skimmer-shadow-2026-12-10.md`): gates not passed, defer stays off. The two disagreements that run found are settled by the text of "Measurement" above, which is binding: (1) the bound is 3/n for zero misses (150 should-wake labels give 200 bp, 300 give 100 bp) and the exact one-sided 95% binomial (Clopper-Pearson) bound when there are misses; it replaces the Wilson bound the code used (250 bp at 0 of 150); (2) `skimmer.promotion_min_labels` counts should-wake labels, since the bound rests on them alone; should-defer labels give the miss rate no denominator and do not count. **Rule-path gate:** `ReadyForPromotion` is also false while any should-wake mention, DM or critical decision was deferred ("zero shadow misses for mention, DM and critical"), whatever the bound. **Owner messages:** the critical rule stands as written, an owner-authored message wakes every member agent of its GC (the owner is the boss; the rule bypasses the scorer and is exempt from the scored cap). It is not scoped to mentions or DMs; an operator who wants less turns `skimmer.mode` to `defer` only after the gates pass and may lower the cost by the digest cadence, not by a different owner rule. The defaults are unchanged.

**Retention [PROPOSED, 2026-11-30, owner pending].** `wake_decisions` and `gate_labels` are derived measurement tables and grow without bound; the GC log never does anything of the kind and is not touched. Two install settings (`skimmer.wake_decisions_retention_days`, `skimmer.gate_labels_retention_days`) default to 0, which keeps every row, so behaviour is unchanged until an operator sets a value. A non-zero value is at least 30 days (the floor; the sweep clamps to it as well). The `skimmer.retention` job (daily, `Bazaar.Server.Skimmer`) deletes in batches of 500, at most 100 batches per table per run, and logs the counts. Measurement safety: a label is deleted only when the label and its decision are both older than the cutoff, so every label on a recent decision stays inside the promotion-gate window; a decision is deleted only once it carries no label. The promotion gate counts every stored label, so an operator should set the label retention well above the time it takes to reach `skimmer.promotion_min_labels`. Without the settings store or the Postgres provider the job does nothing. `fork_link` (doc 26) and `consumer_cursor` (doc 01) are not pruned: `fork_link` is the only record of a fork and survives erasure, and `consumer_cursor` has no timestamp, so age cannot select its rows.

**Shared use of the measurement method [PROPOSED, 2026-12-10, owner pending].** The method above (run an advisory classifier in shadow, label its decisions from owner review and outcomes, report a miss rate and a false-alarm rate with the 3/n upper bound, promote only on a bound the owner has set) is the one measurement pattern in Bazaar for any advisory check. Three new checks reuse it and must not invent their own: the value-label sink check (doc 15 "Value labels"), the origin-set check (doc 59 section 5), and the action critic (doc 15 "Action critic"). The rules for reuse:
- Each check has its own decision and label tables in its own module. None writes to `wake_decisions` or `gate_labels`, which stay the Skimmer's.
- Each defines its own **miss** and **false alarm** in one sentence before it ships (for the critic: a miss is an action the owner later rejected or the outcome reverted that the critic did not flag; a false alarm is a flagged action the owner approved and that worked).
- Labels come from the same three sources in the same order: owner review, then outcome, then agent flag.
- The 3/n figure is reported next to the count, so a rate from a small sample is not read as a rate. For the action critic there is no promotion gate: it is never promoted to authority, so the report is advice to the owner on whether `security.critic.mode = flag` is worth turning on. Anthropic's published figure for a comparable classifier is a 17% miss rate on 52 real overeager actions, which is why none of these checks may replace an approval.
- Extracting the metric arithmetic from `Bazaar.Server.Skimmer` (`ShadowMetrics`) into a shared abstraction is not decided here. Until the owner decides, a check that needs the arithmetic implements it again with the same definitions and a test against the same worked examples (150 labels with no misses give a 2% bound).

## Work packages
1. Schema for the four gate tables, via the explicit migrate command (04; C44), with real-Postgres tests. Depends on implementation plan WP2.
2. Rules stage: pure function. Depends on Wave 0.
3. Scorer contract: prompt builder, closed parser, `FakeScorer`. Depends on Wave 0 and 15's reader-session primitive.
4. Scorer adapter via 05's gateway, with a gatekeeper policy entry. Depends on WP3 and implementation plan WP5.
5. Per-agent consumer: fan-out, ordering, idempotency, fallback, cap, modes. Depends on WP1 to WP4 and 06's inbox service.
6. Digest enqueue and promotion into `inbox_item`. Depends on WP5, 06 and 09.
7. Flag tools and label store. Depends on WP1 and the agent tool surface.
8. Replay and eval harness with adversarial fixtures. Depends on WP3 and WP5.
9. Digest view in Bazaar.Client.Core with an Avalonia.Headless test. Depends on WP6 and 27-client-architecture.md.
10. Run-override check for 26's Lucky controller, only if question 7 picks the override. Depends on WP1 and WP5.

## Conflicts
Remaining (still open after DECISIONS-LOG):
1. **Call unit and savings.** Per-pair or batched cost, and whether defer-only saves turns, are arithmetic only. Re-model from shadow data (question 2).
2. **No measured miss rate.** Chat relevance has no source (research). The scored path stays off until shadow data passes the gates.
3. **Injection-forced wakes.** A scored wake lets injected text force a wake. The cap bounds this; it is not a control.
4. **Ordering across items.** 06 wakes by priority; this doc needs seq order within a GC (question 3).

New, for other docs to fix:
5. **06:** still says the Skimmer "may only move an item from wake now to digest". It must add `Skimmer-promoted` (C08), adopt the single cadence, add the unique key, and state whether its total 30 wakes per hour include scored wakes [PROPOSED: yes] and whether mention-class wakes count toward that total.
6. **09:** its `inbox_item` differs from 06's; drop its copy (C04).
7. **26:** Lucky start uses 06's `brainstorm` wake reason; `gate_run_override` is an alternative only (question 7).
8. **15:** add a quota row for the scored cap (`skimmer.scored_wake_cap_per_hour` as the reference value, C36).
9. **05:** the gatekeeper policy entry and Claude-lane wording must follow C14.

## Questions for the owner
1. **Component or agent?** Default: a platform component with no Soul, memory or tools. An agent identity adds a second surface.
2. **Scorer call unit.** Default: one batched call per message (about $4.39 a month on the note's formula), decided from shadow data. Alternative: one call per (message, agent), about $10.13. The contract already takes a list of agents, so this is a call-shape choice, not a setting.
3. **Catch-up on wake.** Default: seq order within a GC, priority across GCs (06), and the turn includes all pending items.
4. **Who approves shadow to defer?** Default: the owner. Alternative: a Council vote under C32, once "bigger change" is defined (C32 FOLLOW-UP). The thresholds themselves are settings.
5. **Reasons shown to agents?** Default: no. Reasons are logs only, since they are untrusted text and showing them to agents would be a taint decision.
6. **Who labels the offline set?** Default: owner-approved, stored in the private repo, never the public one.
7. **Lucky override mechanism.** Default: 06's `brainstorm` wake reason, with no gate override. Alternative: a `gate_run_override` row for the run, exempt from the scored cap, waking each opted-in agent once at run start (`lucky.max_ideas` is doc 26's per-agent idea cap, not a wake count).

MOVED TO SETTINGS: skimmer.mode, skimmer.threshold_bp, skimmer.scored_wake_cap_per_hour, skimmer.mention_exempt_from_scored_cap, skimmer.dm_always_wakes, skimmer.scorer_model, skimmer.scorer_timeout_ms, skimmer.forced_wake_after_minutes, skimmer.outage_policy, skimmer.queue_depth_limit, skimmer.promotion_min_labels, skimmer.promotion_max_miss_bound_bp, skimmer.digest_quote_mode, skimmer.forced_wake_in_curfew, lucky.run_minutes, lucky.max_ideas (DECISIONS-LOG round 13)
