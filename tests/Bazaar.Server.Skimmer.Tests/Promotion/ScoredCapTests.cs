using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Scoring;
using Bazaar.Server.Skimmer.Shadow;
using static Bazaar.Server.Tests.Skimmer.Promotion.PromotionFakes;

namespace Bazaar.Server.Tests.Skimmer.Promotion;

/// <summary>
/// The promotion guard, the live consumer and the scored cap (doc 13, "Modes", "Scored cap" and "Measurement"). The proofs that matter most:
/// with the default settings nothing is ever woken, and every missing part fails closed.
/// </summary>
public sealed class ScoredCapTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Rig(PromotionConsumer Consumer, MemStore Store, MemSink Sink, FakeScorer Scorer, Func<int> Reads);

    private static Rig Build(
        ShadowSettings settings,
        FakeScorer scorer,
        MemSource source,
        IScoredWakeLedger? ledger,
        PromotionSettings? promotion = null,
        Func<Task<ShadowMetrics>>? metrics = null,
        MemSink? sink = null,
        TimeProvider? time = null)
    {
        sink ??= new MemSink();
        var store = new MemStore();
        var (guard, reads) = Guard(settings, sink, metrics ?? Ready);
        var consumer = new PromotionConsumer(
            new ShadowGate(scorer),
            source,
            store,
            new PromotionPolicy(ledger, time: time, curfew: Outside),
            new PromotionSettingsProvider(promotion ?? new PromotionSettings()),
            sink,
            guard);
        return new Rig(consumer, store, sink, scorer, reads);
    }

    // ---- the default settings can never promote ----

    [Fact]
    public async Task With_the_default_settings_the_live_consumer_wakes_nothing_and_records_nothing()
    {
        var rig = Build(new ShadowSettings(), Scorer(10, 10000), new MemSource(5, mentionSeqs: [2]), new FixedLedger(0));

        Assert.Equal(0, await rig.Consumer.RunOnceAsync(TestGc, Agent, new ShadowSettings(), 200, 50, Ct));

        Assert.Empty(rig.Sink.Wakes);
        Assert.Empty(rig.Store.Rows);
        Assert.Empty(rig.Scorer.Requests);
        Assert.Equal(0, rig.Reads());
    }

    [Theory]
    [InlineData(SkimmerMode.Shadow)]
    [InlineData(SkimmerMode.Off)]
    public async Task The_guard_says_no_outside_defer_mode_and_never_reads_the_report(SkimmerMode mode)
    {
        var (guard, reads) = Guard(new ShadowSettings(mode), new MemSink(), Ready);

        Assert.False(await guard.AllowsLiveAsync(Ct));
        Assert.Equal(0, reads());
    }

    [Fact]
    public async Task The_guard_fails_closed_when_any_part_is_missing_or_not_ready()
    {
        Assert.False(await Guard(Defer(), null, Ready).Guard.AllowsLiveAsync(Ct));
        Assert.False(await Guard(Defer(), new MemSink { Available = false }, Ready).Guard.AllowsLiveAsync(Ct));
        Assert.False(await Guard(Defer(), new MemSink(), null).Guard.AllowsLiveAsync(Ct));
        Assert.False(await Guard(Defer(), new MemSink(), NotReady).Guard.AllowsLiveAsync(Ct));
        Assert.False(await Guard(Defer(), new MemSink(), () => throw new InvalidOperationException("no label store")).Guard.AllowsLiveAsync(Ct));
        Assert.True(await Guard(Defer(), new MemSink(), Ready).Guard.AllowsLiveAsync(Ct));
    }

    [Fact]
    public async Task Defer_mode_with_a_report_that_is_not_ready_wakes_nothing()
    {
        var rig = Build(Defer(), Scorer(10, 10000), new MemSource(3), new FixedLedger(0), metrics: NotReady);

        Assert.Equal(0, await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));

        Assert.Empty(rig.Sink.Wakes);
        Assert.Empty(rig.Store.Rows);
    }

    [Fact]
    public async Task Defer_mode_with_an_unavailable_sink_wakes_nothing()
    {
        var rig = Build(Defer(), Scorer(10, 10000), new MemSource(3), new FixedLedger(0), sink: new MemSink { Available = false });

        Assert.Equal(0, await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));

        Assert.Empty(rig.Store.Rows);
    }

    [Fact]
    public async Task The_unavailable_sink_throws_instead_of_pretending_to_wake()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UnavailablePromotionSink.Instance.WakeAsync(new PromotionWake(Ada, TestGc, 1, PromotionReason.Scored), Ct));
        Assert.False(UnavailablePromotionSink.Instance.IsAvailable);
    }

    // ---- the scored cap ----

    [Fact]
    public async Task A_high_score_wakes_under_the_cap_and_is_recorded_as_a_live_wake()
    {
        var rig = Build(Defer(), Scorer(1, 9000), new MemSource(1), new FixedLedger(19));

        Assert.Equal(1, await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));

        var wake = Assert.Single(rig.Sink.Wakes);
        Assert.Equal(new PromotionWake(Ada, TestGc, 1, PromotionReason.Scored), wake);
        var row = rig.Store.Rows[1];
        Assert.False(row.Shadow);
        Assert.Equal(GatePaths.Scored, row.Path);
        Assert.Equal(GateDecisions.Wake, row.Decision);
    }

    [Fact]
    public async Task A_high_score_at_the_cap_is_deferred_not_dropped_and_wakes_nothing()
    {
        var rig = Build(Defer(), Scorer(1, 9000), new MemSource(1), new FixedLedger(20));

        Assert.Equal(1, await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));

        Assert.Empty(rig.Sink.Wakes);
        var row = rig.Store.Rows[1];
        Assert.False(row.Shadow);
        Assert.Equal(GateDecisions.Defer, row.Decision);
        Assert.Equal(9000, row.ScoreBasisPoints);
    }

    [Fact]
    public async Task The_cap_counts_the_hour_before_now_and_only_scored_wakes_while_mentions_are_exempt()
    {
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var ledger = new FixedLedger(0);
        var rig = Build(Defer(), Scorer(1, 9000), new MemSource(1), ledger, time: new FixedClock(now));

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        var asked = Assert.Single(ledger.Asked);
        Assert.Equal(now - TimeSpan.FromHours(1), asked.Since);
        Assert.True(asked.ScoredOnly);
    }

    [Fact]
    public async Task The_cap_fills_up_across_a_burst_and_the_rest_defer()
    {
        var store = new MemStore();
        var sink = new MemSink();
        var (guard, _) = Guard(Defer(), sink, Ready);
        var consumer = new PromotionConsumer(
            new ShadowGate(Scorer(30, 9500)),
            new MemSource(30),
            store,
            new PromotionPolicy(new StoreLedger(store), curfew: Outside),
            new PromotionSettingsProvider(new PromotionSettings(ScoredWakeCapPerHour: 3)),
            sink,
            guard);

        Assert.Equal(30, await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));

        Assert.Equal(3, sink.Wakes.Count);
        Assert.Equal(3, store.Rows.Values.Count(d => d.Decision == GateDecisions.Wake));
        Assert.Equal(27, store.Rows.Values.Count(d => d.Decision == GateDecisions.Defer));
        Assert.All(store.Rows.Values, d => Assert.False(d.Shadow));
    }

    [Fact]
    public async Task A_cap_of_zero_or_less_allows_no_scored_wake()
    {
        foreach (var cap in new[] { 0, -5 })
        {
            var rig = Build(Defer(), Scorer(1, 10000), new MemSource(1), new FixedLedger(0), new PromotionSettings(ScoredWakeCapPerHour: cap));

            await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

            Assert.Empty(rig.Sink.Wakes);
            Assert.Equal(GateDecisions.Defer, rig.Store.Rows[1].Decision);
        }
    }

    [Fact]
    public async Task Without_a_ledger_a_scored_wake_cannot_be_counted_so_it_defers()
    {
        var rig = Build(Defer(), Scorer(1, 10000), new MemSource(1), ledger: null);

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(rig.Sink.Wakes);
        Assert.Equal(GateDecisions.Defer, rig.Store.Rows[1].Decision);
    }

    [Fact]
    public async Task A_ledger_that_fails_defers_instead_of_waking()
    {
        var rig = Build(Defer(), Scorer(1, 10000), new MemSource(1), new ThrowingLedger());

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(rig.Sink.Wakes);
        Assert.Equal(GateDecisions.Defer, rig.Store.Rows[1].Decision);
    }

    [Fact]
    public async Task A_mention_wakes_even_when_the_cap_is_full_while_mentions_are_exempt()
    {
        var rig = Build(Defer(), Scorer(2, 0), new MemSource(1, mentionSeqs: [1]), new FixedLedger(1000));

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Equal(PromotionReason.Mention, Assert.Single(rig.Sink.Wakes).Reason);
        Assert.Equal(GatePaths.Mention, rig.Store.Rows[1].Path);
        Assert.Equal(GateDecisions.Wake, rig.Store.Rows[1].Decision);
    }

    [Fact]
    public async Task A_mention_counts_toward_the_cap_and_defers_over_it_when_the_exemption_is_off()
    {
        var ledger = new FixedLedger(20);
        var rig = Build(
            Defer(), Scorer(2, 0), new MemSource(1, mentionSeqs: [1]), ledger, new PromotionSettings(MentionExemptFromScoredCap: false));

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(rig.Sink.Wakes);
        Assert.Equal(GateDecisions.Defer, rig.Store.Rows[1].Decision);
        Assert.False(Assert.Single(ledger.Asked).ScoredOnly);
    }

    [Fact]
    public async Task A_quarantined_message_defers_and_wakes_nothing_even_with_room_under_the_cap()
    {
        var rig = Build(Defer(), Scorer(2, 10000), new MemSource(1, quarantinedSeqs: [1]), new FixedLedger(0));

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(rig.Sink.Wakes);
        Assert.Equal(GatePaths.Quarantine, rig.Store.Rows[1].Path);
    }

    // ---- failure and idempotency ----

    [Fact]
    public async Task A_scorer_failure_defers_with_the_scorer_failed_path_and_wakes_nothing()
    {
        var rig = Build(Defer(), FailingScorer(1), new MemSource(1), new FixedLedger(0));

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(rig.Sink.Wakes);
        Assert.Equal(GatePaths.ScorerFailed, rig.Store.Rows[1].Path);
        Assert.Equal(GateDecisions.Defer, rig.Store.Rows[1].Decision);
    }

    [Fact]
    public async Task A_wake_that_cannot_be_written_is_not_recorded_so_the_message_is_decided_again()
    {
        var sink = new MemSink { Fail = new InvalidOperationException("inbox down") };
        var rig = Build(Defer(), Scorer(2, 9000), new MemSource(1), new FixedLedger(0), sink: sink);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));
        Assert.Empty(rig.Store.Rows);

        sink.Fail = null;
        Assert.Equal(1, await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));
        Assert.Single(sink.Wakes);
    }

    [Fact]
    public async Task A_second_pass_over_the_same_messages_makes_no_second_wake()
    {
        var rig = Build(Defer(), Scorer(10, 9000), new MemSource(2), new FixedLedger(0));

        Assert.Equal(2, await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));
        Assert.Equal(0, await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct));

        Assert.Equal(2, rig.Sink.Wakes.Count);
    }

    [Fact]
    public async Task Above_the_queue_depth_limit_the_rules_decide_and_no_scored_wake_happens()
    {
        var rig = Build(Defer(), Scorer(10, 10000), new MemSource(5), new FixedLedger(0));

        await rig.Consumer.RunOnceAsync(TestGc, Agent, Defer(), queueDepthLimit: 2, batchSize: 50, Ct);

        Assert.Empty(rig.Sink.Wakes);
        Assert.Empty(rig.Scorer.Requests);
    }

    private sealed class ThrowingLedger : IScoredWakeLedger
    {
        public Task<int> CountLiveWakesAsync(Guid agentId, DateTimeOffset since, bool scoredOnly, CancellationToken ct) =>
            Task.FromException<int>(new InvalidOperationException("db down"));
    }
}
