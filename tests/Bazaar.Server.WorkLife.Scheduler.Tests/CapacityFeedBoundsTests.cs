using Bazaar.Contracts.Gateway;
using Bazaar.Server.WorkLife.Scheduler;

namespace Bazaar.Server.WorkLife.Scheduler.Tests;

/// <summary>The gateway-to-Resting queue is bounded (doc 09, "Quota signals"): flood it at 10x and memory and counters stay put.</summary>
public sealed class CapacityFeedBoundsTests
{
    private static AgentCapacityChanged Fact(string agent, bool available) =>
        new(agent, available, null, available ? QuotaState.Available : QuotaState.RateLimited);

    [Fact]
    public void A_flood_of_facts_for_the_same_agents_keeps_only_the_latest_each()
    {
        var feed = new CapacityFeed(maxAgents: 50);

        for (var round = 0; round < 10_000; round++)
        {
            for (var a = 0; a < 50; a++)
                feed.Enqueue(Fact($"agent-{a}", available: round % 2 == 0));
        }

        Assert.Equal(50, feed.Backlog);
        Assert.Equal(0, feed.Dropped);
        Assert.Equal(10_000L * 50 - 50, feed.Coalesced);
        var read = new List<AgentCapacityChanged>();
        while (feed.Reader.TryRead(out var change))
            read.Add(change);
        Assert.Equal(50, read.Count);
        Assert.All(read, c => Assert.False(c.Available));
        Assert.Equal(0, feed.Backlog);
    }

    [Fact]
    public void Ten_times_more_agents_than_the_cap_drops_the_excess_and_counts_it()
    {
        var feed = new CapacityFeed(maxAgents: 100);

        for (var a = 0; a < 1000; a++)
            feed.Enqueue(Fact($"agent-{a}", available: false));

        Assert.Equal(100, feed.Backlog);
        Assert.Equal(900, feed.Dropped);
        var count = 0;
        while (feed.Reader.TryRead(out _))
            count++;
        Assert.Equal(100, count);

        // Room is back once the reader has drained.
        feed.Enqueue(Fact("late", available: true));
        Assert.True(feed.Reader.TryRead(out var late));
        Assert.Equal("late", late.AgentId);
    }

    [Fact]
    public async Task The_reader_waits_for_a_fact_and_enqueue_never_blocks()
    {
        var feed = new CapacityFeed(maxAgents: 2);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        var next = feed.Reader.ReadAsync(cts.Token).AsTask();

        Assert.False(next.IsCompleted);
        feed.Enqueue(Fact("a", available: true));

        Assert.Equal("a", (await next).AgentId);
    }
}
