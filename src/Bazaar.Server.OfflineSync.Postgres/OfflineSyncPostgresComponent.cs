using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync.Postgres;

/// <summary>
/// The Postgres provider for the offline sync store as a Bazaar Component. A provider implements a neutral contract and owns no
/// abstractions project of its own, so this class only declares its manifest. The registrations stay in
/// <see cref="OfflineSyncPostgresServiceCollectionExtensions"/>; nothing is registered here yet.
/// </summary>
public sealed class OfflineSyncPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "offline-sync-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["offline-sync:store:postgres"],
        Description: "Postgres provider for the offline sync store, which declares its manifest and leaves registration to the host.",
        Tags: ["data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
