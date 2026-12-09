using Bazaar.Server.OutcomeLedger.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.OutcomeLedger.Postgres;

/// <summary>Postgres provider registration for the outcome ledger module.</summary>
public static class OutcomeLedgerPostgresRegistration
{
    /// <summary>
    /// Also registers the read-only <see cref="IOutcomeLedgerReader"/> when a data source exists. Replaces the ledger store with the Postgres store (tables from common/0013) when the container holds an <c>NpgsqlDataSource</c>;
    /// with none, the neutral fail-closed Unavailable store (keyed <see cref="OutcomeLedgerStoreKeys.Fallback"/>) is used and health names the gap (owner, 2026-12-06: no in-memory fallback). Call after or before <c>AddBazaarOutcomeLedger</c>; this replaces the store either way.
    /// </summary>
    public static IServiceCollection AddOutcomeLedgerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IOutcomeLedgerStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PgOutcomeLedgerStore(dataSource)
                : sp.GetRequiredKeyedService<IOutcomeLedgerStore>(OutcomeLedgerStoreKeys.Fallback)));
        // The read side (doc 11): resolvable only with a database. With none, GetService returns null and consumers report Unavailable.
        services.TryAddSingleton<IOutcomeLedgerReader>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource ? new PgOutcomeLedgerReader(dataSource) : null!);
        return services;
    }
}
