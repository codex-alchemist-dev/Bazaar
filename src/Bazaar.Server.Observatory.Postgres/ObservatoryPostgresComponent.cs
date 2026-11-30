using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Observatory.Postgres;

/// <summary>
/// Registers the Postgres usage and lane readers for the Observatory (doc 23). Needs an <c>NpgsqlDataSource</c> from the host.
/// The price calculator comes from the Observatory module, which prices from the gateway catalogue price table.
/// </summary>
public sealed class ObservatoryPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "observatory-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["observatory"],
        Provides: ["observatory:usage-reader", "observatory:lane-reader", "observatory:usage-hour-store"],
        Description: "Postgres readers for the Observatory usage and lane data, and the usage_hour rollup store.",
        Tags: ["observability", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IUsageReader, PostgresUsageReader>();
        services.AddSingleton<ILaneReader, PostgresLaneReader>();
        services.AddSingleton<PostgresUsageHourStore>();
        services.AddSingleton<IUsageHourStore>(sp => sp.GetRequiredService<PostgresUsageHourStore>());
        services.AddSingleton<IUsageHourReader>(sp => sp.GetRequiredService<PostgresUsageHourStore>());
    }
}
