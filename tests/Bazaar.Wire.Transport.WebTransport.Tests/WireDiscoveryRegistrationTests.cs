using Bazaar.Server.Transport.WebTransport;
using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Transport.WebTransport.Tests;

public class WireDiscoveryRegistrationTests
{
    [Fact]
    public void A_listener_that_is_switched_off_is_not_advertised()
    {
        var services = new ServiceCollection();
        services.AddBazaarWebTransportWireDiscovery(new WebTransportWireListenerOptions { Enabled = false });
        using var provider = services.BuildServiceProvider();

        Assert.Empty(provider.GetServices<IWireDiscoveryContribution>().SelectMany(c => c.Transports));
    }

    [Fact]
    public void An_enabled_listener_is_advertised_only_when_kestrel_supports_it()
    {
        var services = new ServiceCollection();
        services.AddBazaarWebTransportWireDiscovery(new WebTransportWireListenerOptions { Enabled = true });
        using var provider = services.BuildServiceProvider();

        var supported = AppContext.TryGetSwitch(WebTransportWireListener.KestrelSwitch, out var on) && on;
        var expected = supported ? new[] { "webtransport" } : Array.Empty<string>();
        Assert.Equal(expected, provider.GetServices<IWireDiscoveryContribution>().SelectMany(c => c.Transports));
    }
}
