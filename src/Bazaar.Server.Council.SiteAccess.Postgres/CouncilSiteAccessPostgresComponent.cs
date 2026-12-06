using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Council.SiteAccess.Postgres;

/// <summary>
/// The Postgres site triage store (<see cref="CouncilSiteAccessPostgresServiceCollectionExtensions"/>) as a Bazaar Component. It is a
/// provider: the host registers the store after the site access feature, so this component declares the manifest and registers nothing.
/// </summary>
public sealed class CouncilSiteAccessPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "council-site-access-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:council-site-access-postgres"],
        Description: "Postgres provider for the triage report of Council site allowlist votes.",
        Tags: ["company", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleHealth(Manifest);
        services.AddBazaarCouncilSiteAccessPostgres();
    }
}
