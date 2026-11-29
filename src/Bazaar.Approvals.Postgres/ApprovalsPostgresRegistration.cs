using Bazaar.Approvals.Db;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Approvals.Postgres;

public static class ApprovalsPostgresRegistration
{
    /// <summary>
    /// Registers the durable owner-signature stores (doc 32 section 5a): the key registry over <c>approval_key</c> and the single-use
    /// nonce store over <c>owner_nonce</c>. The host must register an <c>NpgsqlDataSource</c> first. Every registration is TryAdd,
    /// so a host or a test can substitute a store before this call.
    /// </summary>
    public static IServiceCollection AddApprovalsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IOwnerKeyRegistry, PostgresOwnerKeyRegistry>();
        services.TryAddSingleton<IOwnerNonceStore, PostgresOwnerNonceStore>();
        return services;
    }
}
