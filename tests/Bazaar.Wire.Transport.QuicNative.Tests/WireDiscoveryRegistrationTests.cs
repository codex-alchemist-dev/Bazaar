using System.Net.Quic;
using Bazaar.Server.Transport.QuicNative;
using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Transport.QuicNative.Tests;

public class WireDiscoveryRegistrationTests
{
    [Fact]
    public void Advertises_quic_only_where_system_net_quic_runs()
    {
        var services = new ServiceCollection();
        services.AddBazaarQuicWireDiscovery();
        using var provider = services.BuildServiceProvider();
        var contributions = provider.GetServices<IWireDiscoveryContribution>().ToArray();

        var expected = QuicListener.IsSupported ? new[] { "quic" } : Array.Empty<string>();
        Assert.Equal(expected, contributions.SelectMany(c => c.Transports));
        Assert.Empty(contributions.SelectMany(c => c.Codecs));
    }
}
