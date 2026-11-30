using Bazaar.Server.StatusIncidents.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.StatusIncidents.Postgres;

/// <summary>Registers the Postgres status stores.</summary>
public static class StatusIncidentsPostgresRegistration
{
    /// <summary>
    /// Replaces the three store ports with the Postgres stores, whichever of the base module and this provider registers first (the base
    /// module's default throws as unbound). The container must hold an <c>NpgsqlDataSource</c>; there is no in-memory fallback.
    /// </summary>
    public static IServiceCollection AddBazaarStatusIncidentsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IStatusComponentStore>(sp => new PostgresStatusComponentStore(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IStatusIncidentStore>(sp => new PostgresStatusIncidentStore(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IStatusSnapshotStore>(sp => new PostgresStatusSnapshotStore(sp.GetRequiredService<NpgsqlDataSource>())));
        return services;
    }
}
