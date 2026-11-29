using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Codec.MessagePack;

/// <summary>Registration of the <c>msgpack</c> codec with the wire discovery route (doc 90 sections 6 and 8).</summary>
public static class MessagePackWireDiscoveryExtensions
{
    /// <summary>Adds the discovery line for <c>msgpack</c>. Call it where the host composes this codec.</summary>
    public static IServiceCollection AddBazaarMessagePackWireDiscovery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IWireDiscoveryContribution, MessagePackWireDiscoveryContribution>();
        return services;
    }
}

/// <summary>The MessagePack line on the discovery route. A codec module lists no transport.</summary>
internal sealed class MessagePackWireDiscoveryContribution : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = [];

    public IReadOnlyList<string> Codecs { get; } = ["msgpack"];
}
