using Bazaar.Server.Org.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Org.Postgres;

/// <summary>Registers the Postgres org relation store that the Company Org Chart module reads and writes through.</summary>
public static class OrgPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="OrgRelationRepository"/> as <see cref="IOrgRelationStore"/> and <see cref="IOrgRelationReader"/> (TryAdd).
    /// Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarOrgPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<OrgRelationRepository>();
        services.TryAddSingleton<IOrgRelationStore>(sp => sp.GetRequiredService<OrgRelationRepository>());
        services.TryAddSingleton<IOrgRelationReader>(sp => sp.GetRequiredService<OrgRelationRepository>());
        return services;
    }
}
