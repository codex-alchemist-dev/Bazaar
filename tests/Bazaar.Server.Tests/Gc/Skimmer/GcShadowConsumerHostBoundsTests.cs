using Bazaar.Server.Gc.Skimmer;
using Bazaar.Server.Gc.Skimmer.Postgres;
using Bazaar.Server.Skimmer.Shadow;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Tests.Gc.Skimmer;

/// <summary>The shadow consumer's GC queue is bounded (doc 13, "Concurrency"): a flood of distinct GCs holds memory at the cap and is counted.</summary>
public sealed class GcShadowConsumerHostBoundsTests
{
    private static GcShadowConsumerHost Host(int max) =>
        new(null!, null!, null!, null!, new GcShadowConsumerOptions(new ShadowSettings(), MaxPendingGcs: max), NullLogger<GcShadowConsumerHost>.Instance);

    [Fact]
    public void Ten_times_more_distinct_gcs_than_the_cap_leaves_the_queue_at_the_cap_and_counts_the_rest()
    {
        var host = Host(100);

        for (var i = 0; i < 1000; i++)
            host.Enqueue(Guid.NewGuid());

        Assert.Equal(100, host.Backlog);
        Assert.Equal(900, host.Dropped);
    }

    [Fact]
    public void A_burst_on_the_same_gc_coalesces_and_is_not_a_drop()
    {
        var host = Host(10);
        var gc = Guid.NewGuid();

        for (var i = 0; i < 100_000; i++)
            host.Enqueue(gc);

        Assert.Equal(1, host.Backlog);
        Assert.Equal(0, host.Dropped);
    }
}
