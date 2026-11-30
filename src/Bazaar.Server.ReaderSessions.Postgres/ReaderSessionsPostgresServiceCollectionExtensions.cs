using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.ReaderSessions.Postgres;

/// <summary>Registers the Postgres hand-over and scratch stores.</summary>
public static class ReaderSessionsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresHandoverStore"/> and <see cref="PostgresReaderScratchStore"/> (TryAdd). Call it before the
    /// component runs so the Postgres scratch store wins over the in-memory default. Needs an <see cref="NpgsqlDataSource"/>.
    /// </summary>
    public static IServiceCollection AddBazaarReaderSessionsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IHandoverStore>(sp => new PostgresHandoverStore(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IReaderScratchStore>(sp => new PostgresReaderScratchStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
