using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Codec.MemoryPack.Tests;

public class WireDiscoveryRegistrationTests
{
    [Fact]
    public void Registers_the_memorypack_codec_and_no_transport()
    {
        var services = new ServiceCollection();
        services.AddBazaarMemoryPackWireDiscovery();
        using var provider = services.BuildServiceProvider();
        var contributions = provider.GetServices<IWireDiscoveryContribution>().ToArray();

        Assert.Equal(["memorypack"], contributions.SelectMany(c => c.Codecs));
        Assert.Empty(contributions.SelectMany(c => c.Transports));
    }
}
