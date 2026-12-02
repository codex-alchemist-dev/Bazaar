using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Quarantine.Postgres;

/// <summary>
/// The manifest of the Postgres quarantine store (doc 15 "Quarantine", doc 40). Its id is <c>quarantine</c>, which is also the
/// migration namespace (folder <c>Sql/components/quarantine</c>). <see cref="AddServices"/> registers only the health contract: the
/// host composes the store with <c>AddBazaarQuarantinePostgres</c> before the modules that read it, so the fail-closed
/// stand-in is never the one bound.
/// </summary>
public sealed class QuarantinePostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "quarantine",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["quarantine:provider:postgres"],
        Description: "Postgres store for quarantine records, so a quarantine survives a restart.",
        Tags: ["security", "storage"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>The host composes <c>AddBazaarQuarantinePostgres</c> (see the class summary); this adds only the health contract.</summary>
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
