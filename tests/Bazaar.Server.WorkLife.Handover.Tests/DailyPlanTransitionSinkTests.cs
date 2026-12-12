using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.WorkLife;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.WorkLife.Handover.Tests;

public sealed class DailyPlanTransitionSinkTests
{
    private static readonly Guid _agent = Guid.NewGuid();
    private static readonly DateTimeOffset _at = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);

    private sealed class Recorder : IAvailabilityTransitionSink
    {
        public int Calls { get; private set; }

        public ValueTask OnTransitionAsync(Guid agentId, AvailabilityTransition transition, DateTimeOffset at, CancellationToken ct)
        {
            Calls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class AlwaysDone : IDrainGate
    {
        public ValueTask<bool> IsDrainCompleteAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult(true);
    }

    private static AvailabilityTransition To(AvailabilityMachineState state, string reason, bool applied = true) =>
        new(new AvailabilitySnapshot(state, [], 1, reason), applied, reason);

    [Fact]
    public async Task Schedule_start_posts_the_plan_and_presence_still_sees_the_transition()
    {
        var inner = new Recorder();
        var poster = new FakePoster();
        var sink = new DailyPlanTransitionSink(inner, poster, new HandoverOptions());

        await sink.OnTransitionAsync(_agent, To(AvailabilityMachineState.OnShift, "ScheduleStart: on shift"), _at, CancellationToken.None);

        Assert.Equal(1, inner.Calls);
        var call = Assert.Single(poster.Calls);
        Assert.Equal(("plan", _agent, _at), (call.Kind, call.Agent, call.At));
    }

    [Theory]
    [InlineData("BreakEnd: on shift")]
    [InlineData("owner emergency")]
    public async Task A_break_end_or_an_emergency_is_not_a_new_shift(string reason)
    {
        var poster = new FakePoster();
        var sink = new DailyPlanTransitionSink(null, poster, new HandoverOptions());

        await sink.OnTransitionAsync(_agent, To(AvailabilityMachineState.OnShift, reason), _at, CancellationToken.None);

        Assert.Empty(poster.Calls);
    }

    [Fact]
    public async Task Other_states_and_unapplied_transitions_post_nothing()
    {
        var poster = new FakePoster();
        var sink = new DailyPlanTransitionSink(null, poster, new HandoverOptions());

        await sink.OnTransitionAsync(_agent, To(AvailabilityMachineState.Draining, "ShiftEnd: draining"), _at, CancellationToken.None);
        await sink.OnTransitionAsync(_agent, To(AvailabilityMachineState.OnShift, "ScheduleStart: on shift", applied: false), _at, CancellationToken.None);

        Assert.Empty(poster.Calls);
    }

    [Fact]
    public async Task A_failing_poster_never_reaches_the_scheduler()
    {
        var sink = new DailyPlanTransitionSink(null, new FakePoster { Throw = true }, new HandoverOptions());

        await sink.OnTransitionAsync(_agent, To(AvailabilityMachineState.OnShift, "ScheduleStart: on shift"), _at, CancellationToken.None);
    }

    [Fact]
    public async Task Registration_wraps_the_registered_gate_and_sink_and_keeps_the_originals_working()
    {
        var originalSink = new Recorder();
        var services = new ServiceCollection();
        services.AddSingleton<IAvailabilityTransitionSink>(originalSink);
        services.AddSingleton<IDrainGate, AlwaysDone>();
        services.AddSingleton<IHandoverPoster>(new FakePoster());
        services.AddBazaarWorkLifeHandover(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();

        Assert.IsType<HandoverDrainGate>(provider.GetRequiredService<IDrainGate>());
        var sink = Assert.IsType<DailyPlanTransitionSink>(provider.GetRequiredService<IAvailabilityTransitionSink>());
        await sink.OnTransitionAsync(_agent, To(AvailabilityMachineState.Off, "x"), _at, CancellationToken.None);
        Assert.Equal(1, originalSink.Calls);
    }

    [Fact]
    public void Options_read_from_configuration_and_fall_back_on_bad_values()
    {
        var good = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:WorkLifeHandover:Enabled"] = "false",
            ["Bazaar:WorkLifeHandover:MaxCards"] = "5",
            ["Bazaar:WorkLifeHandover:WrapUpEnabled"] = "false",
            ["Bazaar:WorkLifeHandover:WrapUpMaxMinutes"] = "3",
        }).Build();
        var bad = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:WorkLifeHandover:MaxCards"] = "0",
            ["Bazaar:WorkLifeHandover:WrapUpMaxMinutes"] = "0",
        }).Build();

        Assert.Equal(new HandoverOptions { Enabled = false, MaxCards = 5, WrapUpEnabled = false, WrapUpMaxMinutes = 3 }, HandoverOptions.Read(good));
        Assert.Equal(new HandoverOptions(), HandoverOptions.Read(bad));
    }
}
