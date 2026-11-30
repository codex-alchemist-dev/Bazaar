using Cdax.Core;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>Detector behaviour on an injected clock (doc 75 sections 5.2 and 9).</summary>
public sealed class WatchdogDetectorTests
{
    [Theory]
    [InlineData(0, Liveness.Alive)]
    [InlineData(59, Liveness.Alive)]
    [InlineData(60, Liveness.Alive)] // exactly the timeout is still alive: silence must exceed it
    [InlineData(61, Liveness.Silent)]
    [InlineData(3600, Liveness.Silent)]
    public void An_instance_is_silent_only_after_its_timeout(int secondsSinceKick, Liveness expected)
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");

        f.Advance(secondsSinceKick);

        Assert.Equal(expected, f.State().Liveness);
    }

    [Fact]
    public void A_service_that_never_kicked_is_unseen_and_never_silent()
    {
        var f = new WatchdogFixture();
        f.Register();

        f.Advance(100_000);

        var state = Assert.Single(f.Detector.Check().States);
        Assert.Equal(Liveness.Unseen, state.Liveness);
        Assert.Empty(f.Detector.Check().SilentServices);
    }

    [Fact]
    public async Task Unseen_raises_unseen_expired_once_and_only_after_the_startup_grace()
    {
        var f = new WatchdogFixture();
        f.Register();
        _ = await f.TickAsync(); // registered event

        f.Advance(f.Options.StartupGraceSeconds);
        Assert.DoesNotContain(await f.TickAsync(), e => e.Kind == WatchdogEventKinds.UnseenExpired);

        f.Advance(1);
        var expired = Assert.Single(await f.TickAsync(), e => e.Kind == WatchdogEventKinds.UnseenExpired);
        Assert.Equal("service:watchdog", expired.Actor.ToString());

        f.Advance(500);
        Assert.DoesNotContain(await f.TickAsync(), e => e.Kind == WatchdogEventKinds.UnseenExpired);
    }

    [Fact]
    public async Task Silence_publishes_one_event_per_transition_not_per_tick()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        _ = await f.TickAsync();

        f.Advance(61);
        var first = await f.TickAsync();
        f.Advance(5);
        var second = await f.TickAsync();

        var silent = Assert.Single(first, e => e.Kind == WatchdogEventKinds.Silent);
        Assert.Equal("i1", silent.InstanceId);
        Assert.Equal("service:watchdog", silent.Actor.ToString());
        Assert.DoesNotContain(second, e => e.Kind == WatchdogEventKinds.Silent);
    }

    [Fact]
    public async Task Recovery_is_published_once_when_kicks_resume()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        f.Advance(61);
        _ = await f.TickAsync();

        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        var recovered = await f.TickAsync();
        var again = await f.TickAsync();

        Assert.Single(recovered, e => e.Kind == WatchdogEventKinds.Recovered);
        Assert.DoesNotContain(again, e => e.Kind == WatchdogEventKinds.Recovered);
    }

    [Fact]
    public async Task A_suspended_instance_is_never_silent_and_raises_nothing()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        f.Registry.Suspend("turn-runner", "i1", WatchdogFixture.Operator, "sleep");
        _ = await f.TickAsync();

        f.Advance(10_000);
        var events = await f.TickAsync();

        Assert.Equal(Liveness.Suspended, f.State().Liveness);
        Assert.DoesNotContain(events, e => e.Kind == WatchdogEventKinds.Silent);
    }

    [Fact]
    public void A_resumed_instance_is_starting_until_its_first_kick_then_alive()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        f.Registry.Suspend("turn-runner", "i1", WatchdogFixture.Operator, "sleep");
        f.Advance(500);

        f.Registry.Resume("turn-runner", "i1", TimeSpan.FromSeconds(30));
        f.Advance(29);
        Assert.Equal(Liveness.Starting, f.State().Liveness);

        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        Assert.Equal(Liveness.Alive, f.State().Liveness);
    }

    [Fact]
    public void A_resumed_instance_that_never_kicks_is_silent_once_the_grace_ends()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Suspend("turn-runner", "i1", WatchdogFixture.Operator, "sleep");
        f.Registry.Resume("turn-runner", "i1", TimeSpan.FromSeconds(30));

        f.Advance(30);

        Assert.Equal(Liveness.Silent, f.State().Liveness);
    }

    [Fact]
    public void A_per_service_override_replaces_the_default_timeout()
    {
        var f = new WatchdogFixture();
        f.Register("model-load", timeout: 300);
        f.Registry.Kick("model-load", "i1", "0.1.0");

        f.Advance(200);
        Assert.Equal(Liveness.Alive, f.State("model-load").Liveness);

        f.Advance(101);
        Assert.Equal(Liveness.Silent, f.State("model-load").Liveness);
    }

    [Fact]
    public void A_healthy_new_instance_does_not_mask_a_hung_old_one()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "old", "0.1.0");
        f.Advance(50);
        f.Registry.Kick("turn-runner", "new", "0.2.0");
        f.Advance(20);

        f.Registry.Kick("turn-runner", "new", "0.2.0");

        Assert.Equal(Liveness.Silent, f.State(instance: "old").Liveness);
        Assert.Equal(Liveness.Alive, f.State(instance: "new").Liveness);
        Assert.Contains("turn-runner", f.Detector.Check().SilentServices);
    }

    [Fact]
    public async Task A_new_version_for_a_known_instance_raises_version_changed_and_the_fleet_lists_both()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "old", "0.1.0+aaa");
        f.Registry.Kick("turn-runner", "i1", "0.1.0+aaa");
        _ = await f.TickAsync();

        f.Registry.Kick("turn-runner", "i1", "0.2.0+bbb");
        var events = await f.TickAsync();

        var changed = Assert.Single(events, e => e.Kind == WatchdogEventKinds.VersionChanged);
        Assert.Equal("0.2.0+bbb", changed.Version);
        Assert.Equal(["0.1.0+aaa", "0.2.0+bbb"], f.Detector.FleetVersions()["turn-runner"]);
    }

    [Fact]
    public async Task Retiring_an_instance_drops_it_and_attributes_the_caller()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");

        f.Registry.Retire("turn-runner", "i1", WatchdogFixture.Operator, "decommissioned");
        var events = await f.TickAsync();
        f.Advance(1000);

        var retired = Assert.Single(events, e => e.Kind == WatchdogEventKinds.Retired);
        Assert.Equal("user:dom", retired.Actor.ToString());
        Assert.Equal("decommissioned", retired.Reason);
        Assert.Equal(Liveness.Unseen, f.State().Liveness);
        Assert.Empty(f.Detector.Check().SilentServices);
    }

    [Fact]
    public async Task Registering_is_an_event_attributed_to_the_owning_module()
    {
        var f = new WatchdogFixture();
        f.Register("turn-runner", "agents");

        var registered = Assert.Single(await f.TickAsync(), e => e.Kind == WatchdogEventKinds.Registered);

        Assert.Equal("service:agents", registered.Actor.ToString());
    }

    [Fact]
    public async Task A_stalled_detector_raises_detector_stalled_on_its_next_pass()
    {
        var f = new WatchdogFixture();
        _ = await f.TickAsync();

        f.Advance((3 * f.Options.CheckIntervalSeconds) + 1);
        Assert.True(f.Detector.IsStalled);
        var events = await f.TickAsync();

        Assert.Single(events, e => e.Kind == WatchdogEventKinds.DetectorStalled);
        Assert.False(f.Detector.IsStalled);
    }

    [Fact]
    public async Task A_sink_that_throws_never_stops_the_others_or_detection()
    {
        var f = new WatchdogFixture();
        var second = new RecordingSink();
        var detector = new WatchdogDetector(f.Registry, [new ThrowingSink(), second], f.Clock, f.Options);
        f.Register();

        await detector.TickAsync(CancellationToken.None);

        Assert.NotEmpty(second.Events);
        Assert.Equal(1, detector.SinkFailures);
        Assert.NotNull(detector.LastCheckAt);
    }

    [Fact]
    public void An_unregistered_service_kick_is_dropped_and_counted()
    {
        var f = new WatchdogFixture();

        f.Registry.Kick("nobody", "i1", "0.1.0");

        Assert.Equal(1, f.Registry.DroppedKicks);
        Assert.Empty(f.Detector.Check().States);
    }

    [Fact]
    public void Kick_listeners_see_every_accepted_kick()
    {
        var seen = new List<Heartbeat>();
        var f = new WatchdogFixture(listeners: [new Listener(seen)]);
        f.Register();

        f.Registry.Kick("turn-runner", "i1", "0.1.0");

        var beat = Assert.Single(seen);
        Assert.Equal(("turn-runner", "i1", "0.1.0"), (beat.ServiceId, beat.InstanceId, beat.Version));
        Assert.Equal(f.Clock.GetUtcNow(), beat.KickedAt);
    }

    [Fact]
    public void An_instance_flood_is_capped_per_service()
    {
        var f = new WatchdogFixture();
        f.Register();

        for (var i = 0; i < WatchdogRegistry.MaxInstancesPerService + 10; i++)
        {
            f.Registry.Kick("turn-runner", $"i{i}", "0.1.0");
        }

        Assert.Equal(WatchdogRegistry.MaxInstancesPerService, f.Detector.Check().States.Count);
        Assert.Equal(10, f.Registry.DroppedKicks);
    }

    private sealed class ThrowingSink : IWatchdogEventSink
    {
        public ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct) => throw new InvalidOperationException("sink down");
    }

    private sealed class Listener(List<Heartbeat> seen) : IKickListener
    {
        public void OnKick(Heartbeat heartbeat) => seen.Add(heartbeat);
    }
}
