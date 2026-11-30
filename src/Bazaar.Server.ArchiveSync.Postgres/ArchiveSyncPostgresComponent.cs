using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.ArchiveSync.Postgres;

/// <summary>
/// The Postgres provider of archive sync (docs/design/76-reimport-and-export-framework.md section 9.4): the target, cursor, manifest and snapshot
/// stores over the <c>archive_sync</c> migration namespace, whose SQL ships with <c>Bazaar.Server.ArchiveSync</c>. The registrations are
/// <see cref="ArchiveSyncPostgresServiceCollectionExtensions.AddBazaarArchiveSyncPostgres"/>, which the host calls next to the other Postgres providers.
/// </summary>
public sealed class ArchiveSyncPostgresComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "archive-sync-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["archive-sync"],
        Provides: ["feature:archive-sync-postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for archive sync: child state, per-stream cursors, confirmed manifests and composite snapshot ids.",
        Tags: ["backup", "postgres", "provider"]);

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

/// <summary>Registers the durable archive sync stores. Call it before the archive sync component's own registrations, so these win over its fail-closed defaults.</summary>
public static class ArchiveSyncPostgresServiceCollectionExtensions
{
    /// <summary>Registers the four Postgres stores (TryAdd). Needs the host's <see cref="NpgsqlDataSource"/>; each resolves it on first use.</summary>
    public static IServiceCollection AddBazaarArchiveSyncPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IArchiveTargetStore>(sp => new PostgresArchiveTargetStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ISyncCursorStore>(sp => new PostgresSyncCursorStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IArchiveManifestStore>(sp => new PostgresArchiveManifestStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IArchiveSnapshotMap>(sp => new PostgresArchiveSnapshotMap(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
