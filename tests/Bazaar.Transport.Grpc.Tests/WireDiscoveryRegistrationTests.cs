using Bazaar.Server.Transport.Grpc;
using Bazaar.Server.Wire.Discovery;
using Bazaar.Wire.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Transport.Grpc.Tests;

public class WireDiscoveryRegistrationTests
{
    [Fact]
    public void Composing_the_grpc_transport_advertises_grpc_and_leaves_grpc_web_off()
    {
        var services = new ServiceCollection();
        services.AddBazaarGrpcTransport();
        using var provider = services.BuildServiceProvider();
        var contributions = provider.GetServices<IWireDiscoveryContribution>().ToArray();

        Assert.Equal(["grpc"], contributions.SelectMany(c => c.Transports));
        Assert.Empty(contributions.SelectMany(c => c.Codecs));
    }

    [Fact]
    public void Operator_list_decides_which_grpc_ids_are_advertised()
    {
        var services = new ServiceCollection();
        services.AddBazaarGrpcWireDiscovery();
        services.Configure<WireTransportsEnabledOptions>(o => o.Enabled = ["grpc", "grpc-web"]);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(["grpc", "grpc-web"], provider.GetServices<IWireDiscoveryContribution>().SelectMany(c => c.Transports));
    }
}
