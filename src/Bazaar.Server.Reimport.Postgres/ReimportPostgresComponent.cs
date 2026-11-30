using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Reimport.Postgres;

/// <summary>
/// The Postgres provider of the re-import module (docs/design/76-reimport-and-export-framework.md section 6.3). It supplies the snapshot and
/// session stores over the <c>reimport</c> migration namespace, whose SQL ships with <c>Bazaar.Server.Reimport</c>. The registrations are
/// <see cref="ReimportPostgresServiceCollectionExtensions.AddBazaarReimportPostgres"/>, which the host calls next to the other Postgres providers.
/// </summary>
public sealed class ReimportPostgresComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reimport-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["reimport"],
        Provides: ["feature:reimport-postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for re-import: snapshot bases, sessions, conflicts, pending writes and rejected fields.",
        Tags: ["portability", "postgres", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
