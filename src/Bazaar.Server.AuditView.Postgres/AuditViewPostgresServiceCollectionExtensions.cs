using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.AuditView.Postgres;

/// <summary>Registers the Postgres read port of the audit viewer.</summary>
public static class AuditViewPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresAuditViewSource"/> as <see cref="IAuditViewSource"/> (TryAdd, so a caller's own wins). The caller
    /// registers the RAW <see cref="NpgsqlDataSource"/> first, so the viewer never reads through the audited data source.
    /// </summary>
    public static IServiceCollection AddBazaarAuditViewPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAuditViewSource>(sp => new PostgresAuditViewSource(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
