using Bazaar.Server.Compliance;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Kodo.Incidents.Compliance;

/// <summary>
/// Adapter that gives the compliance reports their incident log (doc 48 section 12) from the Kodo incident records. It registers
/// <see cref="IIncidentLogSource"/> over <see cref="IIncidentLogReader"/>, which the Kodo incidents Postgres provider supplies. Without this module the report says "not composed".
/// </summary>
public sealed class KodoIncidentsComplianceComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "kodo-incidents-compliance",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["compliance", "kodo-incidents-postgres"],
        Provides: ["compliance:source:incident-log"],
        Description: "Incident log counts (opened, still open, by severity) from the Kodo incident records for compliance reports.",
        Tags: ["privacy", "compliance", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IIncidentLogSource, KodoIncidentLogSource>();
    }
}
