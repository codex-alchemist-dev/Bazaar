using Cdax.Kodo.Incidents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Kodo.Incidents.Postgres;

/// <summary>Registers the durable Kodo incident store.</summary>
public static class KodoIncidentsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgIncidentStore"/> as <see cref="IIncidentStore"/> and <see cref="IIncidentJournal"/> (TryAdd). The incident module
    /// builds its controller over them. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarKodoIncidentsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<PgIncidentStore>(sp => new PgIncidentStore(sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));
        services.TryAddSingleton<IIncidentStore>(sp => sp.GetRequiredService<PgIncidentStore>());
        services.TryAddSingleton<IIncidentJournal>(sp => sp.GetRequiredService<PgIncidentStore>());
        services.TryAddSingleton<IIncidentLogReader>(sp => new PgIncidentLogReader(sp.GetRequiredService<Npgsql.NpgsqlDataSource>));
        return services;
    }
}
