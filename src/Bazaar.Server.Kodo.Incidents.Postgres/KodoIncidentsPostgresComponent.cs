using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Incidents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Kodo.Incidents.Postgres;

/// <summary>The Postgres provider for Kodo incident state and the incident journal (doc 46 section 16.3). It registers the store seams; nothing else.</summary>
public sealed class KodoIncidentsPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "kodo-incidents-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["kodo:provider:incidents-postgres"],
        Description: "Postgres provider for Kodo incident records and the incident journal.",
        Tags: ["observability", "provider", "data"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<NpgsqlDataSource>("data-source"), ModuleProbe.Resolves<IIncidentStore>("incident-store"));
        services.AddBazaarKodoIncidentsPostgres();
    }
}
