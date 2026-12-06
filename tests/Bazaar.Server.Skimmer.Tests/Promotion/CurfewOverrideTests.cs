using Bazaar.Server.Gc.Skimmer;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Rules;
using Bazaar.Server.Skimmer.Settings;
using Bazaar.Server.Skimmer.Shadow;
using Bazaar.Server.WorkLife;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using static Bazaar.Server.Tests.Skimmer.Promotion.PromotionFakes;

namespace Bazaar.Server.Tests.Skimmer.Promotion;

/// <summary>
/// A wake the Skimmer starts on its own does not run in an agent's curfew unless <c>skimmer.forced_wake_in_curfew</c> is true (doc 13, "Design").
/// Doc 09 owns availability; unknown counts as curfew.
/// </summary>
public sealed class CurfewOverrideTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (PromotionConsumer Consumer, MemStore Store, MemSink Sink) Build(
        IAgentCurfewProbe? probe, PromotionSettings promotion, MemSource source, FakeScorerFactory? scorer = null)
    {
        var sink = new MemSink();
        var store = new MemStore();
        var (guard, _) = Guard(Defer(), sink, Ready);
        var consumer = new PromotionConsumer(
            new ShadowGate(scorer?.Create() ?? Scorer(10, 9500)),
            source,
            store,
            new PromotionPolicy(new FixedLedger(0), curfew: probe),
            new PromotionSettingsProvider(promotion),
            sink,
            guard);
        return (consumer, store, sink);
    }

    /// <summary>Lets a test pick a failing scorer without naming the scripted type.</summary>
    private sealed class FakeScorerFactory(Func<Bazaar.Server.Skimmer.Scoring.FakeScorer> create)
    {
        public Bazaar.Server.Skimmer.Scoring.FakeScorer Create() => create();
    }

    [Fact]
    public async Task A_scored_wake_in_curfew_waits_in_the_digest_by_default()
    {
        var (consumer, store, sink) = Build(new FixedCurfew(true), new PromotionSettings(), new MemSource(1));

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(sink.Wakes);
        Assert.Equal(GatePaths.Scored, store.Rows[1].Path);
        Assert.Equal(GateDecisions.Defer, store.Rows[1].Decision);
    }

    [Fact]
    public async Task A_scored_wake_outside_curfew_wakes()
    {
        var (consumer, _, sink) = Build(new FixedCurfew(false), new PromotionSettings(), new MemSource(1));

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Equal(PromotionReason.Scored, Assert.Single(sink.Wakes).Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task A_curfew_that_is_unknown_or_in_force_blocks_a_scored_wake(bool? answer)
    {
        var (consumer, _, sink) = Build(new FixedCurfew(answer), new PromotionSettings(), new MemSource(1));

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(sink.Wakes);
    }

    [Fact]
    public async Task No_probe_and_a_failing_probe_both_block_a_scored_wake()
    {
        var (noProbe, _, noProbeSink) = Build(null, new PromotionSettings(), new MemSource(1));
        var (failing, _, failingSink) = Build(new FixedCurfew(false, throws: true), new PromotionSettings(), new MemSource(1));

        await noProbe.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);
        await failing.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(noProbeSink.Wakes);
        Assert.Empty(failingSink.Wakes);
    }

    [Fact]
    public async Task With_the_override_on_a_scored_wake_runs_in_curfew_and_the_curfew_is_not_even_asked()
    {
        var probe = new FixedCurfew(true);
        var (consumer, _, sink) = Build(probe, new PromotionSettings(ForcedWakeInCurfew: true), new MemSource(1));

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Single(sink.Wakes);
        Assert.Equal(0, probe.Asked);
    }

    [Fact]
    public async Task A_mention_is_not_a_forced_wake_so_curfew_does_not_gate_it_here()
    {
        var (consumer, _, sink) = Build(new FixedCurfew(true), new PromotionSettings(), new MemSource(1, mentionSeqs: [1]));

        await consumer.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Equal(PromotionReason.Mention, Assert.Single(sink.Wakes).Reason);
    }

    [Fact]
    public async Task An_outage_wake_in_curfew_waits_unless_the_override_is_on()
    {
        var promotion = new PromotionSettings(OutagePolicy: SkimmerOutagePolicy.WakeAll, OutageFailureThreshold: 1);
        var failing = new FakeScorerFactory(() => FailingScorer(2));
        var (blocked, _, blockedSink) = Build(new FixedCurfew(true), promotion, new MemSource(1), failing);
        var (allowed, _, allowedSink) = Build(new FixedCurfew(true), promotion with { ForcedWakeInCurfew = true }, new MemSource(1), failing);

        await blocked.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);
        await allowed.RunOnceAsync(TestGc, Agent, Defer(), 200, 50, Ct);

        Assert.Empty(blockedSink.Wakes);
        Assert.Equal(PromotionReason.Outage, Assert.Single(allowedSink.Wakes).Reason);
    }

    [Fact]
    public void The_override_defaults_to_off_in_both_the_record_and_the_registry()
    {
        Assert.False(new PromotionSettings().ForcedWakeInCurfew);
        Assert.False(SkimmerSettings.ForcedWakeInCurfewKey.Default);
    }

    // ---- the schedule-backed probe ----

    private sealed class Schedules(params AgentShiftEntry[] entries) : IAgentScheduleSource
    {
        public int Reads { get; private set; }

        public ValueTask<IReadOnlyList<AgentShiftEntry>> ListAsync(CancellationToken ct)
        {
            Reads++;
            return ValueTask.FromResult<IReadOnlyList<AgentShiftEntry>>(entries);
        }
    }

    private static AgentShiftEntry Entry(Guid agent) => new(
        agent,
        new AgentSchedule(
            "UTC",
            [new ShiftWindow(new HashSet<DayOfWeek>(Enum.GetValues<DayOfWeek>()), new TimeOnly(7, 0), new TimeOnly(23, 0))],
            new CurfewWindow(new TimeOnly(23, 0), new TimeOnly(7, 0))),
        []);

    [Fact]
    public async Task The_probe_reads_curfew_from_the_schedule_and_says_unknown_for_an_agent_with_none()
    {
        var probe = new ScheduleCurfewProbe(new Schedules(Entry(Ada)));
        var night = new DateTimeOffset(2026, 11, 30, 2, 0, 0, TimeSpan.Zero);
        var noon = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        Assert.True(await probe.IsInCurfewAsync(Ada, night, Ct));
        Assert.False(await probe.IsInCurfewAsync(Ada, noon, Ct));
        Assert.Null(await probe.IsInCurfewAsync(Guid.NewGuid(), noon, Ct));
    }

    [Fact]
    public async Task The_probe_caches_the_schedules_for_a_short_time()
    {
        var schedules = new Schedules(Entry(Ada));
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        var probe = new ScheduleCurfewProbe(schedules, clock, TimeSpan.FromSeconds(30));
        var now = clock.Now;

        await probe.IsInCurfewAsync(Ada, now, Ct);
        await probe.IsInCurfewAsync(Ada, now, Ct);
        Assert.Equal(1, schedules.Reads);

        clock.Now = now.AddMinutes(1);
        await probe.IsInCurfewAsync(Ada, now, Ct);
        Assert.Equal(2, schedules.Reads);
    }
}
