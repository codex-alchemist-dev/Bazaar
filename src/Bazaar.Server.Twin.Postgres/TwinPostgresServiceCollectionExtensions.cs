using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Twin.Postgres;

/// <summary>Registers the Postgres Digital Twin fact store.</summary>
public static class TwinPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the <see cref="ITwinFactStore"/> with <see cref="PgTwinFactStore"/> when the container has an <c>NpgsqlDataSource</c>
    /// at resolve time. Without one the in-memory store stays, so a host without a database still runs.
    /// </summary>
    public static IServiceCollection AddBazaarTwinPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ITwinFactStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PgTwinFactStore(dataSource)
                : new Bazaar.Server.Twin.InMemoryTwinFactStore()));
        return services;
    }
}
