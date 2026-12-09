using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Wag.Postgres;

/// <summary>Registers the Postgres WAG grant detail store.</summary>
public static class CredentialBrokerWagPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresWagGrantStore"/> as <see cref="IWagGrantStore"/> (TryAdd) when an <c>NpgsqlDataSource</c> is registered. With none it
    /// registers the fail-closed <see cref="UnavailableWagGrantStore"/>, so a WAG lease is refused <c>Unavailable</c> and never granted from a guess.
    /// Call it before the WAG component.
    /// </summary>
    public static IServiceCollection AddBazaarCredentialBrokerWagPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(NpgsqlDataSource)))
        {
            services.TryAddSingleton(TimeProvider.System);
            services.TryAddSingleton<IWagGrantStore>(sp => new PostgresWagGrantStore(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<TimeProvider>()));
        }
        else
        {
            services.TryAddSingleton<IWagGrantStore, UnavailableWagGrantStore>();
        }

        return services;
    }
}
