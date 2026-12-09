using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.OfflineSync.Postgres;

/// <summary>
/// The Postgres provider for the offline sync store as a Bazaar Component. A provider implements a neutral contract and owns no
/// abstractions project of its own. The registrations live in <see cref="OfflineSyncPostgresServiceCollectionExtensions"/>; this
/// component applies them, so the host's distribution list is the only composition step (doc 56 section 9).
/// </summary>
public sealed class OfflineSyncPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "offline-sync-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["offline-sync"],
        Provides: ["offline-sync:store:postgres"],
        Description: "Postgres provider for offline sync: the durable store, write scope, merge audit and the merge states behind the rules.",
        Tags: ["data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<NpgsqlDataSource>("data-source"));
        services.AddBazaarOfflineSyncPostgres();
    }
}
