using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ColumnSeal.Postgres;

/// <summary>
/// The Postgres provider for column sealing (doc 63 section 9). It supplies the <see cref="Bazaar.Server.ColumnSeal.IColumnDekStore"/> the
/// ColumnSeal component needs. The registration is a TryAdd, so another store provider may take its place.
/// </summary>
public sealed class ColumnSealPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ColumnSealPostgresManifest.ProviderId,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["column-seal", "identity-kek"],
        Provides: ["provider:column-seal-postgres"],
        Description: "Postgres provider for column sealing, storing the wrapped per-column data keys.",
        Tags: ["security", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarColumnSealPostgres(configuration);
    }
}
