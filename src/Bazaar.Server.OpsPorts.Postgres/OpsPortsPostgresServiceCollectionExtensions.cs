using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.OpsPorts.Postgres;

/// <summary>Registers the Postgres-backed ops ports (the doc 51 audit view).</summary>
public static class OpsPortsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresAdminAuditReader"/> as <see cref="IAdminAuditReader"/> (TryAdd), so an owning module's own
    /// implementation wins. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddOpsPortsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAdminAuditReader>(sp => new PostgresAdminAuditReader(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
