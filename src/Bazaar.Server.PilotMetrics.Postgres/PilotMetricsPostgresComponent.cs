using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PilotMetrics.Postgres;

/// <summary>
/// Registers the read-only Postgres sources for the pilot metrics: guard trips, thread activity, owner-accepted outcomes and
/// fake-success flags. Needs an <c>NpgsqlDataSource</c> from the host. It owns no tables and no migrations.
/// </summary>
public sealed class PilotMetricsPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "pilot-metrics-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["pilot-metrics"],
        Provides: ["pilot-metrics:guard-trips", "pilot-metrics:thread-activity", "pilot-metrics:outcomes", "pilot-metrics:fake-success"],
        Description: "Postgres readers for the pilot metrics: loop-guard trips, thread activity, owner-accepted outcomes and fake-success flags.",
        Tags: ["observability", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IGuardTripSource, PostgresGuardTripSource>();
        services.AddSingleton<IThreadActivitySource, PostgresThreadActivitySource>();
        services.AddSingleton<IOutcomeSource, PostgresOwnerAcceptOutcomeSource>();
        services.AddSingleton<IFakeSuccessSource, PostgresFakeSuccessSource>();
    }
}
