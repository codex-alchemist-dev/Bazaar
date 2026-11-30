using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingStore.Postgres;

/// <summary>The coding-store-postgres component (Provider). It registers no services; <see cref="CodingStorePostgresServiceCollectionExtensions"/> adds them.</summary>
public sealed class CodingStorePostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-store-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["coding-store"],
        Provides: ["coding-store:provider:postgres"],
        Description: "Postgres provider for the coding store, keeping coding workspace and review records in PostgreSQL.",
        Tags: ["coding", "data", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
