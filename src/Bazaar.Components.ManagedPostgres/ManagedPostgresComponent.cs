using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Components.ManagedPostgres;

/// <summary>The managed Postgres component. It registers its own services, so a switched-off component leaves no hosted service behind (module off means absent).</summary>
public sealed class ManagedPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "managed-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:managed-postgres"],
        Description: "Managed PostgreSQL: starts a private cluster for the host when the database mode is managed; External mode leaves the secret reference in charge.",
        Tags: ["data", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        // On Windows the DPAPI password store and access restrictor come from the providers-windows component.
        services.AddBazaarManagedPostgres(configuration);
    }
}
