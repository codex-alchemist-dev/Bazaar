using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Observatory.Postgres;

/// <summary>
/// Registers the Postgres usage and lane readers for the Observatory (doc 23). Needs an <c>NpgsqlDataSource</c> from the host.
/// The price calculator is supplied by the host, because the price table lives with the gateway.
/// </summary>
public sealed class ObservatoryPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "observatory-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["observatory"],
        Provides: ["observatory:usage-reader", "observatory:lane-reader"],
        Description: "Postgres readers for the Observatory usage and lane data, with the price calculator supplied by the host.",
        Tags: ["observability", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IUsageReader, PostgresUsageReader>();
        services.AddSingleton<ILaneReader, PostgresLaneReader>();
    }
}
