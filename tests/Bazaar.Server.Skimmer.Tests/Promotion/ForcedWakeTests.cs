using Bazaar.Server.Gc.Skimmer;
using Bazaar.Server.Gc.Skimmer.Postgres;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Shadow;
using Microsoft.Extensions.Logging.Abstractions;
using static Bazaar.Server.Tests.Skimmer.Promotion.PromotionFakes;

namespace Bazaar.Server.Tests.Skimmer.Promotion;

/// <summary>The forced wake (doc 13, "Failure"): an item pending past <c>skimmer.forced_wake_after_minutes</c> wakes, only while live promotion is allowed.</summary>
public sealed class ForcedWakeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _bob = Guid.Parse("0196a1f0-0000-7000-8000-0000000000b2");

    /// <summary>An overdue-item source that behaves like the SQL: oldest first, skips excluded agents and items already woken through the sink.</summary>
    private sealed class MemOverdue(MemSink sink, params OverdueDigestItem[] items) : IOverdueDigestSource
    {
        public List<DateTimeOffset> Cutoffs { get; } = [];

        public Task<IReadOnlyList<OverdueDigestItem>> ListOverdueAsync(
            DateTimeOffset createdBefore, int limit, IReadOnlyCollection<Guid> excludedAgents, CancellationToken ct)
        {
            Cutoffs.Add(createdBefore);
            IReadOnlyList<OverdueDigestItem> list = items
                .Where(i => !excludedAgents.Contains(i.AgentId))
                .Where(i => !sink.Wakes.Any(w => w.AgentId == i.AgentId && w.GcId == i.GcId && w.Seq == i.Seq))
                .Take(limit)
                .ToList();
            return Task.FromResult(list);
        }
    }

    private sealed class PerAgentCurfew(params Guid[] inCurfew) : IAgentCurfewProbe
    {
        public Task<bool?> IsInCurfewAsync(Guid agentId, DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult<bool?>(inCurfew.Contains(agentId));
    }

    private static ForcedWakeSweeper Sweeper(
        ShadowSettings settings,
        MemSink sink,
        IOverdueDigestSource? source,
        IAgentCurfewProbe? curfew,
        PromotionSettings? promotion = null,
        Func<Task<ShadowMetrics>>? metrics = null)
    {
        var (guard, _) = Guard(settings, sink, metrics ?? Ready);
        return new ForcedWakeSweeper(source, sink, curfew, new PromotionSettingsProvider(promotion ?? new PromotionSettings()), guard, new FixedClock(_now));
    }

    private static OverdueDigestItem Item(Guid agent, long seq) => new(agent, TestGc, seq);

    [Fact]
    public async Task With_the_default_settings_the_sweep_reads_nothing_and_wakes_nothing()
    {
        var sink = new MemSink();
        var source = new MemOverdue(sink, Item(Ada, 1), Item(Ada, 2));

        Assert.Equal(0, await Sweeper(new ShadowSettings(), sink, source, Outside).RunOnceAsync(50, Ct));

        Assert.Empty(sink.Wakes);
        Assert.Empty(source.Cutoffs);
    }

    [Theory]
    [InlineData(SkimmerMode.Off)]
    [InlineData(SkimmerMode.Shadow)]
    public async Task Off_and_shadow_never_force_a_wake_even_with_a_ready_report(SkimmerMode mode)
    {
        var sink = new MemSink();
        var source = new MemOverdue(sink, Item(Ada, 1));

        Assert.Equal(0, await Sweeper(new ShadowSettings(mode), sink, source, Outside).RunOnceAsync(50, Ct));

        Assert.Empty(sink.Wakes);
    }

    [Fact]
    public async Task Defer_mode_with_a_report_that_is_not_ready_forces_nothing()
    {
        var sink = new MemSink();
        var source = new MemOverdue(sink, Item(Ada, 1));

        Assert.Equal(0, await Sweeper(Defer(), sink, source, Outside, metrics: NotReady).RunOnceAsync(50, Ct));

        Assert.Empty(sink.Wakes);
        Assert.Empty(source.Cutoffs);
    }

    [Fact]
    public async Task A_missing_source_or_an_unavailable_sink_forces_nothing()
    {
        var sink = new MemSink();
        Assert.Equal(0, await Sweeper(Defer(), sink, null, Outside).RunOnceAsync(50, Ct));

        var down = new MemSink { Available = false };
        var source = new MemOverdue(down, Item(Ada, 1));
        Assert.Equal(0, await Sweeper(Defer(), down, source, Outside).RunOnceAsync(50, Ct));
        Assert.Empty(down.Wakes);
    }

    [Fact]
    public async Task An_overdue_item_is_forced_with_the_forced_reason_and_the_cutoff_is_sixty_minutes_back()
    {
        var sink = new MemSink();
        var source = new MemOverdue(sink, Item(Ada, 7));

        Assert.Equal(1, await Sweeper(Defer(), sink, source, Outside).RunOnceAsync(50, Ct));

        Assert.Equal(new PromotionWake(Ada, TestGc, 7, PromotionReason.Forced), Assert.Single(sink.Wakes));
        Assert.Equal(_now - TimeSpan.FromMinutes(60), Assert.Single(source.Cutoffs));
    }

    [Fact]
    public async Task The_forced_wake_age_is_the_setting()
    {
        var sink = new MemSink();
        var source = new MemOverdue(sink, Item(Ada, 1));

        await Sweeper(Defer(), sink, source, Outside, new PromotionSettings(ForcedWakeAfter: TimeSpan.FromMinutes(5))).RunOnceAsync(50, Ct);

        Assert.Equal(_now - TimeSpan.FromMinutes(5), Assert.Single(source.Cutoffs));
    }

    [Fact]
    public async Task A_second_sweep_forces_nothing_again()
    {
        var sink = new MemSink();
        var sweeper = Sweeper(Defer(), sink, new MemOverdue(sink, Item(Ada, 1), Item(Ada, 2)), Outside);

        Assert.Equal(2, await sweeper.RunOnceAsync(50, Ct));
        Assert.Equal(0, await sweeper.RunOnceAsync(50, Ct));

        Assert.Equal(2, sink.Wakes.Count);
    }

    [Fact]
    public async Task An_agent_in_curfew_is_skipped_and_does_not_starve_the_others()
    {
        var sink = new MemSink();
        var items = Enumerable.Range(1, 5).Select(i => Item(Ada, i)).Concat([Item(_bob, 1)]).ToArray();
        var sweeper = Sweeper(Defer(), sink, new MemOverdue(sink, items), new PerAgentCurfew(Ada));

        Assert.Equal(1, await sweeper.RunOnceAsync(batchSize: 2, Ct));

        Assert.Equal(_bob, Assert.Single(sink.Wakes).AgentId);
    }

    [Fact]
    public async Task With_the_curfew_override_on_an_agent_in_curfew_is_forced()
    {
        var sink = new MemSink();
        var sweeper = Sweeper(
            Defer(), sink, new MemOverdue(sink, Item(Ada, 1)), new PerAgentCurfew(Ada), new PromotionSettings(ForcedWakeInCurfew: true));

        Assert.Equal(1, await sweeper.RunOnceAsync(50, Ct));
    }

    [Fact]
    public async Task An_unknown_curfew_waits_unless_the_override_is_on()
    {
        var sink = new MemSink();
        Assert.Equal(0, await Sweeper(Defer(), sink, new MemOverdue(sink, Item(Ada, 1)), curfew: null).RunOnceAsync(50, Ct));
        Assert.Empty(sink.Wakes);
    }

    [Fact]
    public async Task A_large_backlog_is_worked_through_in_rounds()
    {
        var sink = new MemSink();
        var items = Enumerable.Range(1, 25).Select(i => Item(Ada, i)).ToArray();

        Assert.Equal(25, await Sweeper(Defer(), sink, new MemOverdue(sink, items), Outside).RunOnceAsync(batchSize: 10, Ct));
    }

    [Fact]
    public async Task The_host_survives_a_failing_sweep_and_reports_zero()
    {
        var sink = new MemSink { Fail = new InvalidOperationException("inbox down") };
        var sweeper = Sweeper(Defer(), sink, new MemOverdue(new MemSink(), Item(Ada, 1)), Outside);
        var host = new ForcedWakeHost(sweeper, new GcShadowConsumerOptions(new ShadowSettings()), NullLogger<ForcedWakeHost>.Instance);

        Assert.Equal(0, await host.SweepOnceAsync(Ct));
    }

    [Fact]
    public async Task The_host_on_default_settings_wakes_nothing()
    {
        var sink = new MemSink();
        var sweeper = Sweeper(new ShadowSettings(), sink, new MemOverdue(sink, Item(Ada, 1)), Outside);
        var host = new ForcedWakeHost(sweeper, new GcShadowConsumerOptions(new ShadowSettings()), NullLogger<ForcedWakeHost>.Instance);

        Assert.Equal(0, await host.SweepOnceAsync(Ct));
        Assert.Empty(sink.Wakes);
    }

    [Fact]
    public void The_forced_wake_age_defaults_to_sixty_minutes_and_a_bad_value_falls_back()
    {
        Assert.Equal(TimeSpan.FromMinutes(60), new PromotionSettings().EffectiveForcedWakeAfter);
        Assert.Equal(TimeSpan.FromMinutes(60), new PromotionSettings(ForcedWakeAfter: TimeSpan.Zero).EffectiveForcedWakeAfter);
        Assert.Equal(TimeSpan.FromMinutes(5), new PromotionSettings(ForcedWakeAfter: TimeSpan.FromMinutes(5)).EffectiveForcedWakeAfter);
    }
}
