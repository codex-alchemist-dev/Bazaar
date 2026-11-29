using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Codec.MessagePack.Tests;

public class WireDiscoveryRegistrationTests
{
    [Fact]
    public void Registers_the_msgpack_codec_and_no_transport()
    {
        var services = new ServiceCollection();
        services.AddBazaarMessagePackWireDiscovery();
        using var provider = services.BuildServiceProvider();
        var contributions = provider.GetServices<IWireDiscoveryContribution>().ToArray();

        Assert.Equal(["msgpack"], contributions.SelectMany(c => c.Codecs));
        Assert.Empty(contributions.SelectMany(c => c.Transports));
    }
}
