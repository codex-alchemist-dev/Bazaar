using Cdax.Core;

namespace Bazaar.Server.SleepWake.Tests;

/// <summary>The state machine on a fake clock (doc 75 sections 5.3 and 9).</summary>
public sealed class SleepStateMachineTests
{
    private static SleepFixture One(SleepWakeOptions? options = null, IEnumerable<ISleepGuard>? guards = null)
    {
        var f = new SleepFixture(options, guards: guards, sleepables: ["llama"]);
        f.Register();
        return f;
    }

    [Fact]
    public async Task An_idle_service_drains_then_stops_then_sleeps()
    {
        var f = One();

        await f.SleepAsync();

        Assert.Equal(["drain", "stop"], f.Sleepables["llama"].Calls);
        var slept = Assert.Single(f.Sink.Of(SleepWakeEventKinds.Slept));
        Assert.Equal("service:sleep-wake", slept.Actor.ToString());
        Assert.Equal("idle", slept.Trigger);
    }

    [Fact]
    public async Task A_manual_sleep_records_the_callers_reason_on_the_slept_event()
    {
        var f = One();

        await f.Coordinator.SleepNowAsync("llama", SleepFixture.Operator, "free the GPU", CancellationToken.None);

        var slept = Assert.Single(f.Sink.Of(SleepWakeEventKinds.Slept));
        Assert.Equal(("manual", "free the GPU", SleepFixture.Operator), (slept.Trigger, slept.Reason, slept.Actor));
    }

    [Fact]
    public async Task A_service_that_has_not_been_idle_long_enough_keeps_running()
    {
        var f = One();

        f.Idle(29);
        await f.TickAsync();

        Assert.Equal(SleepState.Running, f.State());
    }

    [Fact]
    public async Task Activity_resets_the_idle_timer()
    {
        var f = One();
        f.Idle(29);

        f.Coordinator.Touch("llama", ActivityKind.Request);
        f.Idle(29);
        await f.TickAsync();

        Assert.Equal(SleepState.Running, f.State());
    }

    [Fact]
    public async Task Nothing_sleeps_while_sleepwake_is_disabled()
    {
        var f = One(new SleepWakeOptions());

        f.Idle(600);
        await f.TickAsync();

        Assert.Equal(SleepState.Running, f.State());
        var refusal = await Assert.ThrowsAsync<SleepRefusedException>(async () =>
            await f.Coordinator.SleepNowAsync("llama", SleepFixture.Operator, "test", CancellationToken.None));
        Assert.Contains("disabled", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_guard_veto_blocks_sleep_and_is_recorded_once_until_it_lifts()
    {
        var guard = new FakeGuard("llama", "agent lease held");
        var f = One(guards: [guard]);
        f.Idle();

        await f.TickAsync();
        await f.TickAsync();

        Assert.Equal(SleepState.Running, f.State());
        Assert.Empty(f.Sleepables["llama"].Calls);
        var vetoes = (await f.Transitions.RecentAsync("llama", 10, CancellationToken.None)).Where(t => t.Trigger == "guard_veto");
        Assert.Single(vetoes);

        guard.Veto = null;
        await f.TickAsync();
        Assert.Equal(SleepState.Sleeping, f.State());
    }

    [Fact]
    public async Task A_guard_that_throws_counts_as_a_veto()
    {
        var f = One(guards: [new FakeGuard("llama") { Throws = true }]);
        f.Idle();

        await f.TickAsync();

        Assert.Equal(SleepState.Running, f.State());
    }

    [Fact]
    public async Task A_guard_for_another_service_does_not_block()
    {
        var f = One(guards: [new FakeGuard("other", "busy")]);

        await f.SleepAsync();
    }

    [Fact]
    public async Task A_drain_that_never_finishes_is_abandoned_at_the_drain_timeout_and_the_service_is_stopped_anyway()
    {
        var f = One();
        f.Sleepables["llama"].DrainHangs = true;
        f.Idle();

        await f.Drive(f.TickAsync());

        Assert.Equal(SleepState.Sleeping, f.State());
        Assert.Equal(["drain", "stop"], f.Sleepables["llama"].Calls);
    }

    [Fact]
    public async Task A_stop_that_hangs_leaves_the_service_failed_and_says_so()
    {
        var f = One();
        f.Sleepables["llama"].StopHangs = true;
        f.Idle();

        await f.Drive(f.TickAsync());

        var status = f.Coordinator.Status("llama");
        Assert.Equal(SleepState.Failed, status.State);
        Assert.Equal("stop timed out", status.Reason);
        Assert.Single(f.Sink.Of(SleepWakeEventKinds.StopFailed));
    }

    [Fact]
    public async Task Sleep_now_by_hand_is_attributed_to_the_caller()
    {
        var f = One();

        await f.Coordinator.SleepNowAsync("llama", SleepFixture.Operator, "free the GPU", CancellationToken.None);

        Assert.Equal(SleepState.Sleeping, f.State());
        var slept = Assert.Single(f.Sink.Of(SleepWakeEventKinds.Slept));
        Assert.Equal("user:dom", slept.Actor.ToString());
        Assert.Equal("manual", slept.Trigger);
    }

    [Fact]
    public async Task Sleep_now_respects_a_guard_and_a_never_policy()
    {
        var guard = new FakeGuard("llama", "in flight");
        var f = One(guards: [guard]);

        var vetoed = await Assert.ThrowsAsync<SleepRefusedException>(async () =>
            await f.Coordinator.SleepNowAsync("llama", SleepFixture.Operator, "x", CancellationToken.None));
        Assert.Contains("in flight", vetoed.Message, StringComparison.Ordinal);

        guard.Veto = null;
        Assert.Equal(SetPolicyResult.Applied, await f.Scheduler.SetPolicyAsync("llama", SleepPolicy.Never, SleepFixture.Operator, CancellationToken.None));
        await Assert.ThrowsAsync<SleepRefusedException>(async () =>
            await f.Coordinator.SleepNowAsync("llama", SleepFixture.Operator, "x", CancellationToken.None));
    }

    [Fact]
    public async Task Probes_and_status_reads_are_never_activity()
    {
        var f = One();
        var before = f.Coordinator.Status("llama").LastActivityAt;
        f.Idle(10);

        _ = f.Coordinator.Status("llama");
        _ = f.Coordinator.All();
        var health = new SleepWakeModuleHealth(f.Coordinator, f.Clock, f.Options);
        _ = await health.ReadinessAsync(CancellationToken.None);
        _ = await health.LivenessAsync(CancellationToken.None);

        Assert.Equal(before, f.Coordinator.Status("llama").LastActivityAt);
    }

    [Fact]
    public async Task Transitions_are_recorded_with_their_trigger_and_actor()
    {
        var f = One();
        await f.SleepAsync();
        await f.WakeAsync();

        var all = await f.Transitions.RecentAsync("llama", 20, CancellationToken.None);

        Assert.Contains(all, t => t is { From: SleepState.Running, To: SleepState.Draining, Trigger: "idle" });
        Assert.Contains(all, t => t is { From: SleepState.Draining, To: SleepState.Sleeping });
        Assert.Contains(all, t => t is { From: SleepState.Sleeping, To: SleepState.Waking, Trigger: "request" } && t.Actor.ToString() == "agent:charles");
        Assert.Contains(all, t => t is { From: SleepState.Waking, To: SleepState.Running });
    }
}
