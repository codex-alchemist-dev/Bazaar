using Bazaar.Server.Modules.Health;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.StatusIncidents.Postgres;

/// <summary>
/// The Postgres provider for the status incidents module (docs/design/77-status-incidents-and-support.md section 16): the component,
/// incident and snapshot stores over the tables the base module migrates (namespace <c>status_incidents</c>). It ships no SQL of its own.
/// </summary>
public sealed class StatusIncidentsPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-incidents-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["status-incidents"],
        Provides: ["status-incidents:store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for the status incidents module: components, incidents, maintenance and snapshot state.",
        Tags: ["status", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<NpgsqlDataSource>("data-source"),
            ModuleProbe.Resolves<IStatusIncidentStore>("incident-store"));
        services.AddBazaarStatusIncidentsPostgres();
    }
}
