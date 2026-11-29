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
    /// Replaces the ledger store with the Postgres store (tables from common/0013). The container must hold an <c>NpgsqlDataSource</c>:
    /// there is no silent in-memory fallback. Call after or before <c>AddBazaarOutcomeLedger</c>; this replaces the store either way.
    /// </summary>
    public static IServiceCollection AddOutcomeLedgerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IOutcomeLedgerStore>(sp =>
            new PgOutcomeLedgerStore(sp.GetRequiredService<NpgsqlDataSource>())));
        return services;
    }
}
