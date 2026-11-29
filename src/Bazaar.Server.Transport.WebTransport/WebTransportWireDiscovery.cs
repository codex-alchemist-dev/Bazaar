using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Transport.WebTransport;

/// <summary>Registration of the <c>webtransport</c> transport with the wire discovery route (doc 90 sections 6 and 9).</summary>
public static class WebTransportWireDiscoveryExtensions
{
    /// <summary>
    /// Adds the discovery line for <c>webtransport</c>. It is advertised only while the listener is <see cref="WebTransportWireListenerOptions.Enabled"/>
    /// and Kestrel's WebTransport switch is on, because the transport ships off by default.
    /// </summary>
    public static IServiceCollection AddBazaarWebTransportWireDiscovery(this IServiceCollection services, WebTransportWireListenerOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton<IWireDiscoveryContribution>(new WebTransportWireDiscoveryContribution(options));
        return services;
    }
}

/// <summary>Lists <c>webtransport</c> when the listener is switched on and Kestrel's WebTransport switch is set, the same test the listener applies.</summary>
internal sealed class WebTransportWireDiscoveryContribution(WebTransportWireListenerOptions options) : IWireDiscoveryContribution
{
    private static readonly string[] _supported = ["webtransport"];
    private static readonly string[] _none = [];

    public IReadOnlyList<string> Transports =>
        options.Enabled && AppContext.TryGetSwitch(WebTransportWireListener.KestrelSwitch, out var on) && on ? _supported : _none;

    public IReadOnlyList<string> Codecs { get; } = [];
}
