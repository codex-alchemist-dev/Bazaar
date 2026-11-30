using Cdax.Core;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>Registration rules and the concurrent registry (doc 75 sections 5.2 and 9).</summary>
public sealed class WatchdogRegistryTests
{
    [Fact]
    public void A_timeout_below_twice_the_kick_interval_is_rejected()
    {
        var f = new WatchdogFixture();

        Assert.Throws<ArgumentException>(() => f.Register(interval: 15, timeout: 29));
        f.Register(interval: 15, timeout: 30);
    }

    [Fact]
    public void The_default_timeout_against_a_slower_service_interval_is_also_held_to_the_floor()
    {
        var f = new WatchdogFixture();

        // 60 s default timeout, a 40 s interval: 60 < 80.
        Assert.Throws<ArgumentException>(() => f.Register(interval: 40));
    }

    [Fact]
    public void A_multi_service_needs_a_written_reason()
    {
        var f = new WatchdogFixture();

        Assert.Throws<ArgumentException>(() =>
            f.Registry.Register(new WatchedServiceDescriptor("bridge", "engines", InstanceMode.Multi, MultiReason: " ")));
        f.Registry.Register(new WatchedServiceDescriptor("bridge", "engines", InstanceMode.Multi, MultiReason: "two engine versions per project"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("has:colon")]
    [InlineData("has/slash")]
    public void A_malformed_service_or_module_id_is_rejected(string id)
    {
        var f = new WatchdogFixture();

        Assert.Throws<ArgumentException>(() => f.Registry.Register(new WatchedServiceDescriptor(id, "agents")));
        Assert.Throws<ArgumentException>(() => f.Registry.Register(new WatchedServiceDescriptor("ok", id)));
    }

    [Fact]
    public void Registering_again_replaces_the_descriptor_and_keeps_the_instances()
    {
        var f = new WatchdogFixture();
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");

        f.Register(timeout: 600);

        Assert.Equal(600, f.State().TimeoutSeconds);
        Assert.Equal(Liveness.Alive, f.State().Liveness);
    }

    [Fact]
    public async Task Many_threads_kicking_while_the_detector_runs_lose_no_instance_and_never_go_silent()
    {
        var f = new WatchdogFixture();
        f.Register();
        const int instances = 32;
        using var stop = new CancellationTokenSource();

        var detector = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await f.Detector.TickAsync(TestContext.Current.CancellationToken);
                _ = f.Detector.Check();
            }
        }, TestContext.Current.CancellationToken);
        var kickers = Enumerable.Range(0, instances)
            .Select(i => Task.Run(() =>
            {
                for (var n = 0; n < 2_000; n++)
                {
                    f.Registry.Kick("turn-runner", $"i{i}", "0.1.0");
                }
            }, TestContext.Current.CancellationToken))
            .ToArray();

        await Task.WhenAll(kickers);
        await stop.CancelAsync();
        await detector;

        var states = f.Detector.Check().States;
        Assert.Equal(instances, states.Count);
        Assert.All(states, s => Assert.Equal(Liveness.Alive, s.Liveness));
        Assert.Equal(0, f.Registry.DroppedKicks);
    }

    [Fact]
    public void Suspending_an_instance_that_was_never_seen_creates_it_suspended()
    {
        var f = new WatchdogFixture();
        f.Register();

        f.Registry.Suspend("turn-runner", "i1", Principal.Service("sleep-wake"), "asleep at start");

        Assert.Equal(Liveness.Suspended, f.State().Liveness);
    }
}
