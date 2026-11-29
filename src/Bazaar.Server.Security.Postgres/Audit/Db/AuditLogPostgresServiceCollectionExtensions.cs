using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Security.Audit.Db;

/// <summary>Registers the Postgres audit log that the host and the setup tools resolve through <see cref="IAuditLog"/>.</summary>
public static class AuditLogPostgresServiceCollectionExtensions
{
    /// <summary>Adds <see cref="PostgresAuditLog"/> as the <see cref="IAuditLog"/> over the given data source. It does not open a connection.</summary>
    public static IServiceCollection AddBazaarAuditLogPostgres(this IServiceCollection services, NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(dataSource);
        services.AddSingleton<IAuditLog>(new PostgresAuditLog(dataSource));
        return services;
    }
}
