using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Engines.Postgres.Grants;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Engines.Postgres;

/// <summary>Registers the Postgres engine grant store and the dispatcher's grant reader.</summary>
public static class EnginesPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="EngineGrantStore"/> and <see cref="IEngineGrantReader"/> as <see cref="PostgresEngineGrantReader"/> (TryAdd).
    /// Needs an <c>NpgsqlDataSource</c> in the container. Without this call the relay keeps its deny-all default.
    /// </summary>
    public static IServiceCollection AddBazaarEnginesPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new EngineGrantStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IEngineGrantReader>(sp => new PostgresEngineGrantReader(sp.GetRequiredService<EngineGrantStore>()));
        return services;
    }
}
