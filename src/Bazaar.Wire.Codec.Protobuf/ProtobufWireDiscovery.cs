using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Codec.Protobuf;

/// <summary>Registration of the <c>protobuf</c> codec with the wire discovery route (doc 90 sections 6 and 8).</summary>
public static class ProtobufWireDiscoveryExtensions
{
    /// <summary>Adds the discovery line for <c>protobuf</c>. Call it where the host composes this codec.</summary>
    public static IServiceCollection AddBazaarProtobufWireDiscovery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IWireDiscoveryContribution, ProtobufWireDiscoveryContribution>();
        return services;
    }
}

/// <summary>The Protobuf line on the discovery route. A codec module lists no transport.</summary>
internal sealed class ProtobufWireDiscoveryContribution : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = [];

    public IReadOnlyList<string> Codecs { get; } = ["protobuf"];
}
