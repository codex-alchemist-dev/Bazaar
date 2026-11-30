using Bazaar.Contracts.Wire;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Sdk.Tests;

public sealed class BazaarClientHeartbeatTests
{
    [Fact]
    public async Task Heartbeat_SendsPingAfterTheServerInterval()
    {
        var time = new FakeTimeProvider();
        await using var server = new FakeServer();
        await using var client = await TestSupport.ConnectAsync(server, TestSupport.Options(time));

        // Advance a second at a time and give the heartbeat loop a moment to run after each step.
        Envelope? ping = null;
        for (int step = 0; step < 60 && ping is null; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            ping = await server.TryNextRequestAsync(TimeSpan.FromMilliseconds(20));
        }

        Assert.Equal(WireTypes.Ping, ping?.T);
        Assert.Null(client.CloseCode);
    }

    [Fact]
    public async Task Heartbeat_ClosesTheConnectionAfterTheSilenceLimit()
    {
        var time = new FakeTimeProvider();
        await using var server = new FakeServer();
        var client = await TestSupport.ConnectAsync(server, TestSupport.Options(time));

        for (int step = 0; step < 150 && !client.Completion.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await client.Completion.WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken);
        Assert.Null(client.CloseCode);

        Envelope first = await server.NextRequestAsync();
        Assert.Equal(WireTypes.Ping, first.T);
        await client.DisposeAsync();
    }
}
