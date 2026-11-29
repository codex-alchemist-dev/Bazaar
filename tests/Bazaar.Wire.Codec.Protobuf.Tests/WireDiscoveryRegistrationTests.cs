using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Codec.Protobuf.Tests;

public class WireDiscoveryRegistrationTests
{
    [Fact]
    public void Registers_the_protobuf_codec_and_no_transport()
    {
        var services = new ServiceCollection();
        services.AddBazaarProtobufWireDiscovery();
        using var provider = services.BuildServiceProvider();
        var contributions = provider.GetServices<IWireDiscoveryContribution>().ToArray();

        Assert.Equal(["protobuf"], contributions.SelectMany(c => c.Codecs));
        Assert.Empty(contributions.SelectMany(c => c.Transports));
    }
}
