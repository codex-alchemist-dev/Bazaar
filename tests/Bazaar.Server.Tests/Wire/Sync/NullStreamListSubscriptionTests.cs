using Bazaar.Contracts.Wire;
using Bazaar.Server.Wire.Sync;
using Bazaar.Wire.Abstractions;
using Xunit;

namespace Bazaar.Server.Tests.Wire.Sync;

public class NullStreamListSubscriptionTests
{
    [Fact]
    public async Task A_subscribe_with_no_stream_list_subscribes_to_nothing_and_does_not_throw()
    {
        using var h = new SyncHarness();
        using var c = h.Connect();

        var outcome = await c.Session.SubscribeAsync(new Subscribe(null!), CancellationToken.None);

        Assert.Empty(c.Session.Streams);
    }
}
