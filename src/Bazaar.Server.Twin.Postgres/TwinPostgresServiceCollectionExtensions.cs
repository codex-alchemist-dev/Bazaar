using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Twin.Postgres;

/// <summary>Registers the Postgres Digital Twin fact store.</summary>
public static class TwinPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgTwinFactStore"/> as the <see cref="ITwinFactStore"/>. It needs the host's shared
    /// <c>NpgsqlDataSource</c> at resolve time; a host without one fails closed when the Twin is first used.
    /// </summary>
    public static IServiceCollection AddBazaarTwinPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ITwinFactStore>(sp => new PgTwinFactStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
