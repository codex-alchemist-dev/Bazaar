using System.Net.Quic;
using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Transport.QuicNative;

/// <summary>Registration of the <c>quic</c> transport with the wire discovery route (doc 90 sections 6 and 9).</summary>
public static class QuicWireDiscoveryExtensions
{
    /// <summary>Adds the discovery line for <c>quic</c>, shown only where System.Net.Quic runs. Call it where the host composes this transport.</summary>
    public static IServiceCollection AddBazaarQuicWireDiscovery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IWireDiscoveryContribution, QuicWireDiscoveryContribution>();
        return services;
    }
}

/// <summary>Advertises <c>quic</c> only where the platform supports it, so the route never lists a transport that cannot start (doc 90 section 9).</summary>
internal sealed class QuicWireDiscoveryContribution : IWireDiscoveryContribution
{
    private static readonly string[] _supported = ["quic"];
    private static readonly string[] _none = [];

    public IReadOnlyList<string> Transports => QuicListener.IsSupported ? _supported : _none;

    public IReadOnlyList<string> Codecs { get; } = [];
}
