using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.AuditAnomaly.Postgres;

/// <summary>The Postgres containment store and audit event source for the anomaly module (doc 48 section 5.6). It ships no SQL of its own: the base module migrates the table.</summary>
public sealed class AuditAnomalyPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-anomaly-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit-anomaly"],
        Provides: ["audit-anomaly:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres store for anomaly containments and the audit-log event source for the anomaly rules.",
        Tags: ["audit", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<NpgsqlDataSource>("data-source"));
        services.AddSingleton<IContainmentStore>(sp => new PostgresContainmentStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<IAnomalyEventSource>(sp => new PostgresAnomalyEventSource(sp.GetRequiredService<NpgsqlDataSource>()));
    }
}
