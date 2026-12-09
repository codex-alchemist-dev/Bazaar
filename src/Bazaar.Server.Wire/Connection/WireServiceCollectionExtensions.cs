using Bazaar.Contracts.Wire.Codec;
using Bazaar.Wire.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Wire.Connection;

/// <summary>Registration of the wire connection module (doc 02 WP4).</summary>
public static class WireServiceCollectionExtensions
{
    /// <summary>
    /// Adds the connection manager, the transport hand-off, the idempotent request layer and the JSON codec. Transport modules (WebSocket, gRPC, QUIC) add themselves. The host registers an
    /// <see cref="IConnectionAuthenticator"/> and any <see cref="IWireRequestHandler"/>s.
    /// </summary>
    public static IServiceCollection AddBazaarWire(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WireOptions>()
            .Bind(configuration.GetSection(WireOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<WireOptions>, WireOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireCodec, JsonWireCodec>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, PingHandler>());
        services.TryAddSingleton<WireConnectionRegistry>();
        services.TryAddSingleton<IWireConnectionDirectory>(sp => sp.GetRequiredService<WireConnectionRegistry>());
        services.TryAddSingleton<IdempotentRequestExecutor>();
        services.TryAddSingleton<WireConnectionManager>();
        services.TryAddSingleton<IWireConnectionHandoff, WireConnectionHandoff>();
        services.TryAddSingleton<IWireTransportAuthenticator, ConnectionAuthenticatorAdapter>();
        services.AddHostedService<WireTransportListenerHost>();
        services.AddHostedService<WireShutdownCloser>();
        return services;
    }
}
