using System.Text.Json;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Scoring;
using Bazaar.Server.Skimmer.Settings;
using Bazaar.Server.Skimmer.Shadow;
using Cdax.Settings;
using static Bazaar.Server.Tests.Skimmer.Promotion.PromotionFakes;

namespace Bazaar.Server.Tests.Skimmer.Promotion;

/// <summary>The outage policy (doc 13, "Failure"): rules only by default, wake_all only in a full outage and only when the operator chose it.</summary>
public sealed class OutagePolicyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeScorerStep Fail() => FakeScorerStep.Throws(new InvalidOperationException("gateway down"));

    private static FakeScorerStep Good(int score) => FakeScorerStep.Returns([new RelevanceResult(Ada, Category.Chat, score)]);

    private static (PromotionConsumer Consumer, MemStore Store, MemSink Sink) Build(
        ShadowSettings settings, IEnumerable<FakeScorerStep> steps, MemSource source, PromotionSettings promotion, IScoredWakeLedger? ledger = null)
    {
        var sink = new MemSink();
        var store = new MemStore();
        var (guard, _) = Guard(settings, sink, Ready);
        var consumer = new PromotionConsumer(
            new ShadowGate(new FakeScorer(steps)),
            source,
            store,
            new PromotionPolicy(ledger ?? new FixedLedger(0), curfew: Outside),
            new PromotionSettingsProvider(promotion),
            sink,
            guard);
        return (consumer, store, sink);
    }

    [Fact]
    public async Task The_default_policy_keeps_every_message_deferred_through_a_long_outage()
    {
        var (consumer, store, sink) = Build(Defer(), Enumerable.Repeat(Fail(), 10), new MemSource(10), new PromotionSettings());

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(sink.Wakes);
        Assert.Equal(10, store.Rows.Count);
        Assert.All(store.Rows.Values, d =>
        {
            Assert.Equal(GatePaths.ScorerFailed, d.Path);
            Assert.Equal(GateDecisions.Defer, d.Decision);
        });
    }

    [Fact]
    public async Task Wake_all_waits_for_a_full_outage_then_wakes_every_unmatched_message()
    {
        var promotion = new PromotionSettings(OutagePolicy: SkimmerOutagePolicy.WakeAll, OutageFailureThreshold: 3);
        var (consumer, store, sink) = Build(Defer(), Enumerable.Repeat(Fail(), 5), new MemSource(5), promotion);

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        // Failures 1 and 2 are single failed calls, not an outage; from the third on everything wakes.
        Assert.Equal(GateDecisions.Defer, store.Rows[1].Decision);
        Assert.Equal(GateDecisions.Defer, store.Rows[2].Decision);
        Assert.All([3L, 4L, 5L], seq => Assert.Equal(GateDecisions.Wake, store.Rows[seq].Decision));
        Assert.Equal([3L, 4L, 5L], sink.Wakes.Select(w => w.Seq));
        Assert.All(sink.Wakes, w => Assert.Equal(PromotionReason.Outage, w.Reason));
        Assert.All(store.Rows.Values, d =>
        {
            Assert.Equal(GatePaths.ScorerFailed, d.Path);
            Assert.False(d.Shadow);
        });
    }

    [Fact]
    public async Task One_good_scorer_call_ends_the_outage()
    {
        var promotion = new PromotionSettings(OutagePolicy: SkimmerOutagePolicy.WakeAll, OutageFailureThreshold: 2);
        var steps = new[] { Fail(), Fail(), Good(100), Fail(), Fail() };
        var (consumer, store, sink) = Build(Defer(), steps, new MemSource(5), promotion);

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Equal([2L, 5L], sink.Wakes.Select(w => w.Seq));
        Assert.Equal(GatePaths.Default, store.Rows[3].Path);
        Assert.Equal(GateDecisions.Defer, store.Rows[3].Decision);
        Assert.Equal(GateDecisions.Defer, store.Rows[4].Decision);
    }

    [Fact]
    public async Task A_full_outage_wake_ignores_the_scored_cap_because_it_is_not_a_scored_wake()
    {
        var promotion = new PromotionSettings(ScoredWakeCapPerHour: 0, OutagePolicy: SkimmerOutagePolicy.WakeAll, OutageFailureThreshold: 1);
        var (consumer, _, sink) = Build(Defer(), [Fail()], new MemSource(1), promotion, new FixedLedger(1000));

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Single(sink.Wakes);
    }

    [Fact]
    public async Task Wake_all_never_wakes_a_quarantined_message()
    {
        var promotion = new PromotionSettings(OutagePolicy: SkimmerOutagePolicy.WakeAll, OutageFailureThreshold: 1);
        var (consumer, store, sink) = Build(
            Defer(), Enumerable.Repeat(Fail(), 3), new MemSource(3, quarantinedSeqs: [1, 2, 3]), promotion);

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(sink.Wakes);
        Assert.All(store.Rows.Values, d => Assert.Equal(GatePaths.Quarantine, d.Path));
    }

    [Fact]
    public async Task Wake_all_wakes_nothing_while_the_mode_is_shadow()
    {
        var promotion = new PromotionSettings(OutagePolicy: SkimmerOutagePolicy.WakeAll, OutageFailureThreshold: 1);
        var (consumer, store, sink) = Build(new ShadowSettings(), Enumerable.Repeat(Fail(), 3), new MemSource(3), promotion);

        Assert.Equal(0, await consumer.RunOnceAsync(TestGc, Agent, new ShadowSettings(), 200, 50, Ct));

        Assert.Empty(sink.Wakes);
        Assert.Empty(store.Rows);
    }

    [Fact]
    public async Task A_rules_only_pass_over_the_queue_limit_says_nothing_about_the_scorer()
    {
        var promotion = new PromotionSettings(OutagePolicy: SkimmerOutagePolicy.WakeAll, OutageFailureThreshold: 1);
        var (consumer, _, sink) = Build(Defer(), [], new MemSource(5), promotion);

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), queueDepthLimit: 2, batchSize: 50, Ct);

        Assert.Empty(sink.Wakes);
    }

    [Fact]
    public void The_monitor_counts_a_streak_and_a_threshold_below_one_reads_as_one()
    {
        var monitor = new ScorerOutageMonitor();
        Assert.False(monitor.InOutage(0));
        monitor.RecordFailure();
        Assert.True(monitor.InOutage(0));
        Assert.False(monitor.InOutage(2));
        monitor.RecordFailure();
        Assert.True(monitor.InOutage(2));
        monitor.RecordSuccess();
        Assert.Equal(0, monitor.ConsecutiveFailures);
        Assert.False(monitor.InOutage(1));
    }

    [Fact]
    public async Task An_unreadable_settings_store_gives_the_safe_policy_and_the_exemption_default()
    {
        var provider = new PromotionSettingsProvider(
            new PromotionSettings(OutagePolicy: SkimmerOutagePolicy.WakeAll, MentionExemptFromScoredCap: false), new ThrowingStore());

        var settings = await provider.GetAsync(Ada, Ct);

        Assert.Equal(SkimmerOutagePolicy.RulesOnly, settings.OutagePolicy);
        Assert.False(settings.MentionExemptFromScoredCap);
    }

    [Fact]
    public void The_doc_defaults_are_rules_only_and_a_cap_of_twenty()
    {
        var defaults = new PromotionSettings();

        Assert.Equal(SkimmerOutagePolicy.RulesOnly, defaults.OutagePolicy);
        Assert.Equal(20, defaults.ScoredWakeCapPerHour);
        Assert.True(defaults.MentionExemptFromScoredCap);
        Assert.Equal(SkimmerOutagePolicy.RulesOnly, SkimmerSettings.OutagePolicyKey.Default);
    }

    private sealed class ThrowingStore : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromException<T>(new InvalidOperationException("store down"));

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
