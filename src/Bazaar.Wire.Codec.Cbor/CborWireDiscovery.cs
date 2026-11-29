using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Codec.Cbor;

/// <summary>Registration of the <c>cbor</c> codec with the wire discovery route (doc 90 sections 6 and 8).</summary>
public static class CborWireDiscoveryExtensions
{
    /// <summary>Adds the discovery line for <c>cbor</c>. Call it where the host composes this codec.</summary>
    public static IServiceCollection AddBazaarCborWireDiscovery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IWireDiscoveryContribution, CborWireDiscoveryContribution>();
        return services;
    }
}

/// <summary>The CBOR (RFC 8949) line on the discovery route. A codec module lists no transport.</summary>
internal sealed class CborWireDiscoveryContribution : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = [];

    public IReadOnlyList<string> Codecs { get; } = ["cbor"];
}
