using Bazaar.Server.Wire.Discovery;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Wire.Codec.MemoryPack;

/// <summary>Registration of the <c>memorypack</c> codec with the wire discovery route (doc 90 sections 6 and 8).</summary>
public static class MemoryPackWireDiscoveryExtensions
{
    /// <summary>Adds the discovery line for <c>memorypack</c>. Call it where the host composes this codec.</summary>
    public static IServiceCollection AddBazaarMemoryPackWireDiscovery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IWireDiscoveryContribution, MemoryPackWireDiscoveryContribution>();
        return services;
    }
}

/// <summary>The MemoryPack line on the discovery route. A codec module lists no transport.</summary>
internal sealed class MemoryPackWireDiscoveryContribution : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = [];

    public IReadOnlyList<string> Codecs { get; } = ["memorypack"];
}
