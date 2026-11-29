using Bazaar.Server.OutcomeLedger;
using Bazaar.Server.OutcomeLedger.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.OutcomeLedger.Postgres;

/// <summary>Postgres provider registration for the outcome ledger module.</summary>
public static class OutcomeLedgerPostgresRegistration
{
    /// <summary>
    /// Replaces the ledger store with the Postgres store when an <c>NpgsqlDataSource</c> is registered (tables from common/0013),
    /// otherwise the in-memory store. Call after or before <c>AddBazaarOutcomeLedger</c>; this replaces the store either way.
    /// </summary>
    public static IServiceCollection AddOutcomeLedgerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IOutcomeLedgerStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PgOutcomeLedgerStore(dataSource)
                : new InMemoryOutcomeLedgerStore()));
        return services;
    }
}
