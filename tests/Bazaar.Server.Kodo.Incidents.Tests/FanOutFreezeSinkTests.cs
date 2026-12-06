using Bazaar.Server.Kodo.Incidents;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Kodo.Incidents.Tests;

public class FanOutFreezeSinkTests
{
    private sealed class Listener(string name, bool fail = false) : IKodoFreezeListener
    {
        public List<string> Calls { get; } = [];
        public string Name => name;

        public ValueTask ApplyAsync(string incidentId, CancellationToken cancellationToken)
        {
            Calls.Add("apply:" + incidentId);
            return fail ? throw new InvalidOperationException("boom") : ValueTask.CompletedTask;
        }

        public ValueTask ReleaseAsync(string incidentId, CancellationToken cancellationToken)
        {
            Calls.Add("release:" + incidentId);
            return fail ? throw new InvalidOperationException("boom") : ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Every_listener_is_applied_and_released()
    {
        Listener a = new("a");
        Listener b = new("b");
        FanOutFreezeSink sink = new([a, b], NullLogger<FanOutFreezeSink>.Instance);

        await sink.ApplyAsync("inc-1", TestContext.Current.CancellationToken);
        await sink.ReleaseAsync("inc-1", TestContext.Current.CancellationToken);

        Assert.Equal(["apply:inc-1", "release:inc-1"], a.Calls);
        Assert.Equal(["apply:inc-1", "release:inc-1"], b.Calls);
    }

    [Fact]
    public async Task A_failing_listener_does_not_stop_the_rest_and_the_failure_is_still_reported()
    {
        Listener bad = new("bad", fail: true);
        Listener good = new("good");
        FanOutFreezeSink sink = new([bad, good], NullLogger<FanOutFreezeSink>.Instance);

        IOException error = await Assert.ThrowsAsync<IOException>(async () => await sink.ApplyAsync("inc-2", TestContext.Current.CancellationToken));

        Assert.Single(Assert.IsType<AggregateException>(error.InnerException).InnerExceptions);
        Assert.Equal(["apply:inc-2"], good.Calls);
    }

    [Fact]
    public async Task With_no_listeners_the_freeze_is_a_no_op()
    {
        FanOutFreezeSink sink = new([], NullLogger<FanOutFreezeSink>.Instance);
        await sink.ApplyAsync("inc-3", TestContext.Current.CancellationToken);
        await sink.ReleaseAsync("inc-3", TestContext.Current.CancellationToken);
    }
}
