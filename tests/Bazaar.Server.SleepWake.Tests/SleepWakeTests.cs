using Cdax.Core;

namespace Bazaar.Server.SleepWake.Tests;

/// <summary>Waking: coalescing, timeouts, retries, wake storms, dependency wake (doc 75 sections 5.3 and 9).</summary>
public sealed class SleepWakeTests
{
    private static async Task<SleepFixture> Sleeping(SleepWakeOptions? options = null, Dictionary<string, string[]>? deps = null, params string[] ids)
    {
        var f = new SleepFixture(options, deps, sleepables: ids.Length == 0 ? ["llama"] : ids);
        foreach (var id in f.Sleepables.Keys)
        {
            f.Register(id);
        }

        f.Idle();
        await f.TickAsync();
        return f;
    }

    [Fact]
    public async Task A_request_wakes_a_sleeping_service_and_attributes_the_requester()
    {
        var f = await Sleeping();

        await f.WakeAsync();

        Assert.Equal(SleepState.Running, f.State());
        Assert.Equal(1, f.Sleepables["llama"].Starts);
        var woke = Assert.Single(f.Sink.Of(SleepWakeEventKinds.Woke));
        Assert.Equal("agent:charles", woke.Actor.ToString());
        Assert.Equal("request", woke.Trigger);
        Assert.Equal(1, f.Coordinator.Status("llama").WakesLastHour);
    }

    [Fact]
    public async Task Waking_a_running_service_does_nothing()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Register();

        await f.WakeAsync();

        Assert.Equal(0, f.Sleepables["llama"].Starts);
    }

    [Fact]
    public async Task Many_concurrent_wakes_share_one_start()
    {
        var f = await Sleeping();
        f.Sleepables["llama"].ReadyGate = new TaskCompletionSource();

        var callers = Enumerable.Range(0, 25).Select(_ => f.WakeAsync()).ToArray();
        while (f.State() != SleepState.Waking)
        {
            await Task.Yield();
        }

        Assert.All(callers, c => Assert.False(c.IsCompleted));
        f.Sleepables["llama"].ReadyGate!.SetResult();
        await Task.WhenAll(callers);

        Assert.Equal(1, f.Sleepables["llama"].Starts);
        Assert.Equal(SleepState.Running, f.State());
        Assert.Single(f.Sink.Of(SleepWakeEventKinds.Woke));
    }

    [Fact]
    public async Task A_wake_that_never_becomes_ready_times_out_to_failed_and_everyone_hears_it()
    {
        var f = await Sleeping();
        f.Sleepables["llama"].NeverReady = true;

        var first = f.WakeAsync();
        var second = f.WakeAsync();
        await f.Drive(Task.WhenAll(first.ContinueWith(_ => { }, TaskScheduler.Default), second.ContinueWith(_ => { }, TaskScheduler.Default)));

        await Assert.ThrowsAsync<WakeFailedException>(() => first);
        await Assert.ThrowsAsync<WakeFailedException>(() => second);
        Assert.Equal(SleepState.Failed, f.State());
        var failed = Assert.Single(f.Sink.Of(SleepWakeEventKinds.WakeFailed));
        Assert.Equal("service:sleep-wake", failed.Actor.ToString());
        Assert.Contains("30 s", failed.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_start_that_throws_fails_the_wake_without_leaking_the_exception_text()
    {
        var f = await Sleeping();
        f.Sleepables["llama"].StartThrows = true;

        var ex = await Assert.ThrowsAsync<WakeFailedException>(() => f.WakeAsync());

        Assert.DoesNotContain("boom", ex.Message, StringComparison.Ordinal);
        Assert.Equal(SleepState.Failed, f.State());
    }

    [Fact]
    public async Task The_automatic_retries_stop_at_wake_retry_max_and_a_force_wake_clears_it()
    {
        var f = await Sleeping();
        f.Sleepables["llama"].StartThrows = true;

        for (var attempt = 0; attempt < 3; attempt++) // the first try and wake_retry_max (2) retries
        {
            await Assert.ThrowsAsync<WakeFailedException>(() => f.WakeAsync());
        }

        Assert.Equal(3, f.Sleepables["llama"].Starts);
        var refused = await Assert.ThrowsAsync<WakeFailedException>(() => f.WakeAsync());
        Assert.Contains("force wake", refused.Message, StringComparison.Ordinal);
        Assert.Equal(3, f.Sleepables["llama"].Starts);

        f.Sleepables["llama"].StartThrows = false;
        await f.Coordinator.ForceWakeAsync("llama", SleepFixture.Operator, "operator retry", CancellationToken.None);

        Assert.Equal(SleepState.Running, f.State());
        var force = Assert.Single(f.Sink.Of(SleepWakeEventKinds.ForceWake));
        Assert.Equal("user:dom", force.Actor.ToString());
        Assert.Equal("operator retry", force.Reason);
    }

    [Fact]
    public async Task More_wakes_than_the_hourly_limit_pins_the_service_awake_and_says_so_once()
    {
        var f = new SleepFixture(new SleepWakeOptions { Enabled = true, MaxWakesPerHour = 3 }, sleepables: ["llama"]);
        f.Register();
        for (var i = 0; i < 4; i++)
        {
            await f.Coordinator.SleepNowAsync("llama", SleepFixture.Operator, "flap", CancellationToken.None);
            await f.WakeAsync();
        }

        Assert.Single(f.Sink.Of(SleepWakeEventKinds.PinnedAwake));

        f.Idle(45);
        await f.TickAsync();
        Assert.Equal(SleepState.Running, f.State()); // pinned: idle but not slept

        f.Idle(30); // the wakes are now more than an hour old
        await f.TickAsync();
        Assert.Equal(SleepState.Sleeping, f.State());
        Assert.Single(f.Sink.Of(SleepWakeEventKinds.PinnedAwake));
    }

    [Fact]
    public async Task Hard_dependencies_wake_first_in_graph_order()
    {
        var f = await Sleeping(null, new Dictionary<string, string[]> { ["api"] = ["db", "cache"] }, "db", "cache", "api");

        await f.WakeAsync("api");

        Assert.All(["db", "cache", "api"], id => Assert.Equal(SleepState.Running, f.State(id)));
        Assert.Equal(["db", "cache", "api"], f.StartOrder);
        Assert.Contains(f.Sink.Of(SleepWakeEventKinds.Woke), e => e.ServiceId == "db" && e.Trigger == "dependency");
    }

    [Fact]
    public async Task A_dependency_that_fails_to_wake_leaves_the_dependent_failed_with_the_cause_named()
    {
        var f = await Sleeping(null, new Dictionary<string, string[]> { ["api"] = ["db"] }, "db", "api");
        f.Sleepables["db"].StartThrows = true;

        var ex = await Assert.ThrowsAsync<WakeFailedException>(() => f.WakeAsync("api"));

        Assert.Contains("hard dependency 'db'", ex.Message, StringComparison.Ordinal);
        Assert.Equal(SleepState.Failed, f.State("api"));
        Assert.Equal(0, f.Sleepables["api"].Starts);
    }

    [Fact]
    public async Task A_scheduled_only_service_does_not_wake_on_a_request_but_does_on_a_schedule_or_by_hand()
    {
        var f = new SleepFixture(sleepables: ["batch"]);
        f.Coordinator.Register(SleepFixture.Profile("batch", SleepPolicy.ScheduledOnly));
        f.Idle();
        await f.TickAsync();
        Assert.Equal(SleepState.Sleeping, f.State("batch"));

        await Assert.ThrowsAsync<WakeFailedException>(() => f.WakeAsync("batch"));
        Assert.Equal(SleepState.Sleeping, f.State("batch"));

        await f.WakeAsync("batch", WakeReason.Schedule);
        Assert.Equal(SleepState.Running, f.State("batch"));
    }

    [Fact]
    public async Task A_wake_that_arrives_while_draining_waits_and_then_wakes()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Register();
        f.Sleepables["llama"].DrainHangs = true;
        f.Idle();

        var sleep = f.TickAsync();
        while (f.State() != SleepState.Draining)
        {
            await Task.Yield();
        }

        var wake = f.WakeAsync();
        await f.Drive(Task.WhenAll(sleep, wake));

        Assert.Equal(SleepState.Running, f.State());
        Assert.Equal(1, f.Sleepables["llama"].Starts);
    }

    [Fact]
    public async Task Sleep_and_wake_suspend_and_resume_the_watchdog_instances_of_the_service()
    {
        var suspension = new FakeSuspension();
        var f = new SleepFixture(
            suspension: suspension, watchdog: new FakeWatchdogReader(("llama", "i1"), ("other", "o1")), sleepables: ["llama"]);
        f.Register();

        await f.SleepAsync();
        await f.WakeAsync();

        Assert.Equal(["suspend llama/i1 by service:sleep-wake", "resume llama/i1"], suspension.Log);
    }
}
