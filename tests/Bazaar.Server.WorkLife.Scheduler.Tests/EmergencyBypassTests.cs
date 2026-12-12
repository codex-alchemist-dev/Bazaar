using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.WorkLife.Scheduler.Tests;

/// <summary>Vacation blocks from the calendar and the owner emergency bypass (doc 09 WP8 and WP10, C35).</summary>
public class EmergencyBypassTests
{
    private static readonly Guid _ada = ShiftSchedulerTests.Ada;
    private static readonly DateTimeOffset _sundayNight = new(2026, 11, 22, 23, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Monday(int hour, int minute = 0) => new(2026, 11, 23, hour, minute, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public Rig(DateTimeOffset start, params CalendarEvent[] events)
        {
            Time = new FakeTimeProvider(start);
            Source.Set(new AgentShiftEntry(_ada, ShiftSchedulerTests.WeekdayNine(), events));
            Scheduler = new ShiftScheduler(Source, Store, new ImmediateDrainGate(), new ShiftSchedulerOptions(), Time, Sink);
        }

        public FakeTimeProvider Time { get; }

        public InMemoryAgentScheduleSource Source { get; } = new();

        public InMemoryAvailabilityStateStore Store { get; } = new();

        public ShiftSchedulerTests.RecordingSink Sink { get; } = new();

        public ShiftScheduler Scheduler { get; }

        public async Task TickAtAsync(DateTimeOffset at)
        {
            Time.SetUtcNow(at);
            await Scheduler.TickAsync(Ct);
        }

        public async Task<EmergencyOutcome> BypassAtAsync(DateTimeOffset at, bool curfew = true, bool onBreak = true)
        {
            Time.SetUtcNow(at);
            return await Scheduler.BypassAsync(_ada, curfew, onBreak, Ct);
        }

        public AvailabilityMachineState State() => Scheduler.SnapshotOf(_ada)!.State;
    }

    private static CalendarEvent Vacation(DateTimeOffset from, DateTimeOffset to) => new(Guid.NewGuid(), "vacation", from, to, affectsAvailability: true);

    [Fact]
    public async Task A_vacation_block_keeps_the_agent_on_vacation_through_every_tick_and_it_is_never_overwritten()
    {
        var rig = new Rig(_sundayNight, Vacation(Monday(0), Monday(0).AddDays(3)));

        foreach (var hour in new[] { 9, 12, 16 })
        {
            await rig.TickAtAsync(Monday(hour));
            Assert.Equal(AvailabilityMachineState.Vacation, rig.State());
        }

        Assert.Equal(AvailabilityMachineState.Vacation, await rig.Store.LoadAsync(_ada, Ct));
    }

    [Fact]
    public async Task An_emergency_brings_a_vacationing_agent_on_shift_and_holds_it_until_the_vacation_ends()
    {
        var rig = new Rig(_sundayNight, Vacation(Monday(0), Monday(20)));
        await rig.TickAtAsync(Monday(10));
        Assert.Equal(AvailabilityMachineState.Vacation, rig.State());

        Assert.Equal(EmergencyOutcome.BypassedVacation, await rig.BypassAtAsync(Monday(10, 5)));
        Assert.Equal(AvailabilityMachineState.OnShift, rig.State());
        Assert.Equal(AvailabilityMachineState.OnShift, await rig.Store.LoadAsync(_ada, Ct));

        // Later ticks do not undo it while the emergency holds, which is until the schedule's next change.
        await rig.TickAtAsync(Monday(11));
        await rig.TickAtAsync(Monday(16));
        Assert.Equal(AvailabilityMachineState.OnShift, rig.State());

        // Then the agent winds down as usual and is back on vacation: the bypass never ended the vacation block.
        await rig.TickAtAsync(Monday(18));
        await rig.TickAtAsync(Monday(18, 1));
        Assert.Equal(AvailabilityMachineState.Vacation, rig.State());
    }

    [Fact]
    public async Task An_emergency_at_night_follows_the_curfew_setting()
    {
        var refused = new Rig(_sundayNight);
        await refused.TickAtAsync(_sundayNight);
        Assert.Equal(EmergencyOutcome.NotBypassed, await refused.BypassAtAsync(_sundayNight, curfew: false));
        Assert.Equal(AvailabilityMachineState.Off, refused.State());

        var allowed = new Rig(_sundayNight);
        await allowed.TickAtAsync(_sundayNight);
        Assert.Equal(EmergencyOutcome.BypassedOffShift, await allowed.BypassAtAsync(_sundayNight));
        Assert.Equal(AvailabilityMachineState.OnShift, allowed.State());
    }

    [Fact]
    public async Task An_emergency_for_an_agent_already_on_shift_changes_nothing_and_an_unknown_agent_is_reported()
    {
        var rig = new Rig(_sundayNight);
        await rig.TickAtAsync(Monday(10));

        Assert.Equal(EmergencyOutcome.AlreadyOnShift, await rig.BypassAtAsync(Monday(10, 1)));
        Assert.Equal(EmergencyOutcome.UnknownAgent, await rig.Scheduler.BypassAsync(Guid.NewGuid(), true, true, Ct));
    }
}
