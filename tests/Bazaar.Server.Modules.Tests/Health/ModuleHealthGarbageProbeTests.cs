using Bazaar.Server.Modules.Health;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Modules.Tests.Health;

/// <summary>Probes that block, return nothing, or return a status outside the enum (doc 46 section 10.3).</summary>
public sealed class ModuleHealthGarbageProbeTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_probe_that_blocks_before_its_first_await_does_not_block_the_caller_and_times_out()
    {
        var clock = new FakeTimeProvider(_start);
        using var release = new ManualResetEventSlim();
        ValueTask<ModuleHealthCheck> Blocking(CancellationToken _)
        {
            release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);
            return ValueTask.FromResult(new ModuleHealthCheck(ModuleHealthStatus.Healthy, "late", _start));
        }

        var started = Task.Run(
            () => ModuleHealthProbeRunner.RunAsync(Blocking, clock, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);
        try
        {
            // Without the pool hop the probe runs inline, so RunAsync never returns its task.
            var pending = await started.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            clock.Advance(TimeSpan.FromSeconds(5));
            var result = await pending;
            Assert.Equal(ModuleHealthStatus.Failing, result.Status);
            Assert.Equal("probe timed out", result.Reason);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_probe_that_returns_null_is_failing_not_an_exception()
    {
        var clock = new FakeTimeProvider(_start);

        var result = await ModuleHealthProbeRunner.RunAsync(_ => ValueTask.FromResult<ModuleHealthCheck>(null!), clock, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(ModuleHealthStatus.Failing, result.Status);
    }

    [Fact]
    public void A_status_outside_the_enum_reads_as_unknown_never_healthy()
    {
        var garbage = new ModuleHealthCheck((ModuleHealthStatus)99, "garbage", _start);

        var aggregate = ModuleHealthAggregator.Aggregate([new ModuleHealthReport("m", [garbage])]);

        Assert.Equal(ModuleHealthStatus.Unknown, aggregate.Status);
        Assert.NotEqual(ModuleHealthLight.Green, aggregate.Light);
        Assert.True(aggregate.Score <= ModuleHealthAggregator.UnknownScoreCap);
    }
}
