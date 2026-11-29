using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.AuditReader.Postgres;

/// <summary>Registers the Postgres audit row source.</summary>
public static class AuditReaderPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresAuditRowSource"/> as <see cref="IAuditRowSource"/> (TryAdd). The admin audit reader needs this
    /// source; it needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarAuditReaderPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAuditRowSource>(sp => new PostgresAuditRowSource(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
