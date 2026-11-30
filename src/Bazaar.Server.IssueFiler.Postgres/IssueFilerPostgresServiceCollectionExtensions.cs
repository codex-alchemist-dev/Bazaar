using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.IssueFiler.Postgres;

/// <summary>Registers the Postgres-backed Issue Filer stores.</summary>
public static class IssueFilerPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the ledger as <see cref="IIssueLedgerWriter"/> and <see cref="IIssueLedgerReader"/> (TryAdd). Needs the shared
    /// <c>NpgsqlDataSource</c> and an <c>ITransactionalAuditLog</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarIssueFilerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<PostgresIssueLedger>();
        services.TryAddSingleton<IIssueLedgerWriter>(sp => sp.GetRequiredService<PostgresIssueLedger>());
        services.TryAddSingleton<IIssueLedgerReader>(sp => sp.GetRequiredService<PostgresIssueLedger>());
        return services;
    }
}
