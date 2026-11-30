using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Reimport.Postgres;

/// <summary>Registers the durable re-import stores. Call it before the re-import component's own registrations, so these win over its fail-closed defaults.</summary>
public static class ReimportPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresSnapshotStore"/> and <see cref="PostgresReimportSessionStore"/> (TryAdd). Needs the host's
    /// <see cref="NpgsqlDataSource"/>; each store resolves it on first use.
    /// </summary>
    public static IServiceCollection AddBazaarReimportPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISnapshotStore>(sp => new PostgresSnapshotStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IReimportSessionStore>(sp => new PostgresReimportSessionStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
