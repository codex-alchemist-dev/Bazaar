using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.GcMetadata.Postgres;

/// <summary>Registers the Postgres sources for the GC metadata component.</summary>
public static class GcMetadataPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgDmAccessLedger"/>, <see cref="PgGcHeaderSource"/> and <see cref="PgDmDirectory"/> (TryAdd). The component's DM access flow needs
    /// them, so the host calls this next to the component. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarGcMetadataPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDmAccessLedger>(sp => new PgDmAccessLedger(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IGcHeaderSource>(sp => new PgGcHeaderSource(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IDmDirectory>(sp => new PgDmDirectory(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
