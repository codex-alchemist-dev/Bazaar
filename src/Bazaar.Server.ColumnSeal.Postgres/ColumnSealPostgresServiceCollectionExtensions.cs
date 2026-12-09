using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.ColumnSeal.Postgres;

/// <summary>Registers the Postgres column DEK store for the column sealing component.</summary>
public static class ColumnSealPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresColumnDekStore"/> as <see cref="IColumnDekStore"/> (TryAdd), with the cache size read from
    /// <paramref name="configuration"/> the same way <see cref="ColumnSealComponent"/> reads it. The host calls this next to the
    /// component. Needs an <c>NpgsqlDataSource</c> and an <c>IKekProvider</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarColumnSealPostgres(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = ColumnSealComponent.ReadOptions(configuration);
        services.TryAddSingleton<IColumnDekStore>(sp => new PostgresColumnDekStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<IKekProvider>(),
            options));
        // The column DEK wraps move off a retained KEK generation in the re-wrap pass (doc 14); the store needs only the data source.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKekRewrapStore, PostgresColumnDekRewrapStore>(
            sp => new PostgresColumnDekRewrapStore(sp.GetRequiredService<NpgsqlDataSource>())));
        return services;
    }
}
