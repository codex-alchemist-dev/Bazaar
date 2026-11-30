using Bazaar.Server.Modules.Health;
using Bazaar.Server.Souls.Postgres.Retirement;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Souls.Postgres;

/// <summary>
/// The Postgres provider component of the souls module. Binds the soul bindings, the soul versioning service and the retirement ledger to Postgres. It needs an <c>NpgsqlDataSource</c> in the container, supplied by the host.
/// </summary>
public sealed class SoulsPostgresComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "souls-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["souls"],
        Provides: ["provider:souls-postgres"],
        Description: "Postgres provider for souls, storing soul bindings, versions and the retirement ledger.",
        Tags: ["agents", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarSoulBindingsPostgres();
        services.AddBazaarSoulVersioningPostgres();
        services.AddBazaarRetirementLedgerPostgres();
    }
}
