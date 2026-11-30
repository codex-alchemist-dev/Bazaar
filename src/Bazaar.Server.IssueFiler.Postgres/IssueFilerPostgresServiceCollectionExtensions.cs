using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.IssueFiler.Postgres;

/// <summary>Registers the Postgres-backed Issue Filer stores.</summary>
public static class IssueFilerPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the state stores and the ledger as <see cref="IIssueLedgerWriter"/> and <see cref="IIssueLedgerReader"/> (TryAdd). Needs the shared
    /// <c>NpgsqlDataSource</c> and an <c>ITransactionalAuditLog</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarIssueFilerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<PostgresIssueLedger>();
        services.TryAddSingleton<IIssueLedgerWriter>(sp => sp.GetRequiredService<PostgresIssueLedger>());
        services.TryAddSingleton<IIssueLedgerReader>(sp => sp.GetRequiredService<PostgresIssueLedger>());
        services.TryAddSingleton<PostgresIssueState>();
        services.TryAddSingleton<IIssueGroupStore>(sp => sp.GetRequiredService<PostgresIssueState>());
        services.TryAddSingleton<IIssueRefStore>(sp => sp.GetRequiredService<PostgresIssueState>());
        services.TryAddSingleton<IIssueHoldStore>(sp => sp.GetRequiredService<PostgresIssueState>());
        services.TryAddSingleton<IIssueConsentStore>(sp => sp.GetRequiredService<PostgresIssueState>());
        services.TryAddSingleton<IIssueRateStore>(sp => sp.GetRequiredService<PostgresIssueState>());
        return services;
    }
}
