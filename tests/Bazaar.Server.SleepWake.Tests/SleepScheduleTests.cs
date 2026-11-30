namespace Bazaar.Server.SleepWake.Tests;

/// <summary>Schedules: parsing, the tick, and no catch-up burst (doc 75 section 5.3, Schedules).</summary>
public sealed class SleepScheduleTests
{
    private static readonly DateTimeOffset _noon = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("03:30", "2026-12-01T03:30:00+00:00")]
    [InlineData("12:00", "2026-12-01T12:00:00+00:00")] // exactly now is not in the future
    [InlineData("12:01", "2026-11-30T12:01:00+00:00")]
    [InlineData("03:30 UTC", "2026-12-01T03:30:00+00:00")]
    public void A_daily_row_wakes_at_the_next_occurrence_strictly_after_now(string spec, string expected)
    {
        Assert.True(SleepSchedule.TryFirst(SleepScheduleKind.DailyAt, spec, _noon, out var first, out var error), error);

        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), first);
    }

    [Theory]
    [InlineData("PT6H", 6 * 60)]
    [InlineData("PT1M", 1)]
    [InlineData("P1D", 24 * 60)]
    public void An_interval_row_first_wakes_one_interval_from_now(string spec, int minutes)
    {
        Assert.True(SleepSchedule.TryFirst(SleepScheduleKind.Interval, spec, _noon, out var first, out _));

        Assert.Equal(_noon.AddMinutes(minutes), first);
    }

    [Fact]
    public void A_once_row_wakes_at_its_instant()
    {
        Assert.True(SleepSchedule.TryFirst(SleepScheduleKind.Once, "2026-12-25T08:00:00Z", _noon, out var first, out _));

        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero), first);
        Assert.Null(SleepSchedule.Next(SleepScheduleKind.Once, "2026-12-25T08:00:00Z", _noon));
    }

    [Theory]
    [InlineData(SleepScheduleKind.DailyAt, "25:00")]
    [InlineData(SleepScheduleKind.DailyAt, "3:30pm")]
    [InlineData(SleepScheduleKind.DailyAt, "")]
    [InlineData(SleepScheduleKind.DailyAt, "03:30 Nowhere/Land")]
    [InlineData(SleepScheduleKind.Interval, "PT30S")]
    [InlineData(SleepScheduleKind.Interval, "six hours")]
    [InlineData(SleepScheduleKind.Once, "tomorrow")]
    public void A_spec_that_does_not_parse_is_rejected_not_guessed(SleepScheduleKind kind, string spec)
    {
        Assert.False(SleepSchedule.TryFirst(kind, spec, _noon, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public async Task A_due_row_wakes_its_service_once_as_the_module_and_moves_to_the_next_occurrence()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Register();
        await f.SleepAsync();
        var row = await f.Scheduler.AddScheduleAsync("llama", SleepScheduleKind.Interval, "PT2H", SleepFixture.Operator, CancellationToken.None);
        Assert.Equal(f.Clock.GetUtcNow().AddHours(2), f.Coordinator.Status("llama").NextWakeAt);

        f.Clock.Advance(TimeSpan.FromHours(2));
        await f.Scheduler.TickAsync(CancellationToken.None);

        Assert.Equal(SleepState.Running, f.State());
        var woke = Assert.Single(f.Sink.Of(SleepWakeEventKinds.Woke));
        Assert.Equal("service:sleep-wake", woke.Actor.ToString());
        Assert.Equal("schedule", woke.Trigger);
        var after = Assert.Single(await f.Schedules.ListAsync(CancellationToken.None));
        Assert.Equal(row.Id, after.Id);
        Assert.Equal(f.Clock.GetUtcNow().AddHours(2), after.NextWakeAt);
    }

    [Fact]
    public async Task A_row_that_is_days_overdue_wakes_once_and_does_not_replay_the_missed_runs()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Register();
        await f.SleepAsync();
        await f.Scheduler.AddScheduleAsync("llama", SleepScheduleKind.DailyAt, "03:00", SleepFixture.Operator, CancellationToken.None);

        f.Clock.Advance(TimeSpan.FromDays(5)); // the server was down for five days
        await f.Scheduler.TickAsync(CancellationToken.None);
        await f.Scheduler.TickAsync(CancellationToken.None);

        Assert.Equal(1, f.Sleepables["llama"].Starts);
        var row = Assert.Single(await f.Schedules.ListAsync(CancellationToken.None));
        Assert.True(row.NextWakeAt > f.Clock.GetUtcNow());
        Assert.True(row.NextWakeAt - f.Clock.GetUtcNow() <= TimeSpan.FromDays(1));
    }

    [Fact]
    public async Task A_once_row_wakes_then_disables_itself()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Register();
        await f.SleepAsync();
        var at = f.Clock.GetUtcNow().AddHours(1).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        await f.Scheduler.AddScheduleAsync("llama", SleepScheduleKind.Once, at, SleepFixture.Operator, CancellationToken.None);

        f.Clock.Advance(TimeSpan.FromHours(1));
        await f.Scheduler.TickAsync(CancellationToken.None);

        Assert.Equal(SleepState.Running, f.State());
        Assert.False(Assert.Single(await f.Schedules.ListAsync(CancellationToken.None)).Enabled);
    }

    [Fact]
    public async Task A_failed_scheduled_wake_does_not_stop_the_tick_or_replay_next_tick()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Register();
        await f.SleepAsync();
        f.Sleepables["llama"].StartThrows = true;
        await f.Scheduler.AddScheduleAsync("llama", SleepScheduleKind.Interval, "PT1H", SleepFixture.Operator, CancellationToken.None);

        f.Clock.Advance(TimeSpan.FromHours(1));
        await f.Scheduler.TickAsync(CancellationToken.None);
        await f.Scheduler.TickAsync(CancellationToken.None);

        Assert.Equal(1, f.Sleepables["llama"].Starts);
        Assert.Equal(SleepState.Failed, f.State());
    }

    [Fact]
    public async Task Nothing_is_scheduled_to_run_while_sleepwake_is_disabled()
    {
        var f = new SleepFixture(new SleepWakeOptions(), sleepables: ["llama"]);
        f.Register();
        await f.Scheduler.AddScheduleAsync("llama", SleepScheduleKind.Interval, "PT1H", SleepFixture.Operator, CancellationToken.None);

        f.Clock.Advance(TimeSpan.FromHours(3));
        await f.Scheduler.TickAsync(CancellationToken.None);

        Assert.Equal(0, f.Sleepables["llama"].Starts);
    }

    [Fact]
    public async Task A_schedule_for_a_service_that_never_sleeps_or_with_a_bad_spec_is_refused()
    {
        var f = new SleepFixture(sleepables: ["llama", "kodo"]);
        f.Register();
        f.Coordinator.Register(SleepFixture.Profile("kodo"));

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await f.Scheduler.AddScheduleAsync("kodo", SleepScheduleKind.Interval, "PT1H", SleepFixture.Operator, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await f.Scheduler.AddScheduleAsync("ghost", SleepScheduleKind.Interval, "PT1H", SleepFixture.Operator, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await f.Scheduler.AddScheduleAsync("llama", SleepScheduleKind.DailyAt, "noonish", SleepFixture.Operator, CancellationToken.None));
    }

    [Fact]
    public async Task Adding_and_removing_a_schedule_is_a_policy_changed_event_by_the_changer()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Register();

        var row = await f.Scheduler.AddScheduleAsync("llama", SleepScheduleKind.Interval, "PT1H", SleepFixture.Operator, CancellationToken.None);
        await f.Scheduler.RemoveScheduleAsync(row.Id, SleepFixture.Agent, CancellationToken.None);

        var events = f.Sink.Of(SleepWakeEventKinds.PolicyChanged);
        Assert.Equal(["user:dom", "agent:charles"], events.Select(e => e.Actor.ToString()));
        Assert.Null(f.Coordinator.Status("llama").NextWakeAt);
        Assert.Empty(await f.Schedules.ListAsync(CancellationToken.None));
    }
}
