using Bazaar.Server.Wire.Discovery;
using Bazaar.Wire.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Transport.Grpc;

/// <summary>Registration of the gRPC transports with the wire discovery route (doc 90 sections 6 and 9).</summary>
public static class GrpcWireDiscoveryExtensions
{
    /// <summary>Adds the discovery line for <c>grpc</c> and <c>grpc-web</c>. <see cref="GrpcTransportServiceCollectionExtensions.AddBazaarGrpcTransport"/> calls it.</summary>
    public static IServiceCollection AddBazaarGrpcWireDiscovery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<WireTransportsEnabledOptions>();
        services.AddSingleton<IWireDiscoveryContribution, GrpcWireDiscoveryContribution>();
        return services;
    }
}

/// <summary>Lists the gRPC transports the operator has enabled. Read on every discovery request, so an operator change shows up live.</summary>
internal sealed class GrpcWireDiscoveryContribution(IOptionsMonitor<WireTransportsEnabledOptions> enabled) : IWireDiscoveryContribution
{
    private static readonly string[] _transports = [WireNames.Grpc, WireNames.GrpcWeb];

    public IReadOnlyList<string> Transports
    {
        get
        {
            var options = enabled.CurrentValue;
            return [.. _transports.Where(options.IsEnabled)];
        }
    }

    public IReadOnlyList<string> Codecs { get; } = [];
}
