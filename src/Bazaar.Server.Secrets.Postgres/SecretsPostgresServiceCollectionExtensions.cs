using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Secrets.Postgres;

/// <summary>Registers the Postgres adapters of the secret store.</summary>
public static class SecretsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the agent registry, the encrypted secret record repository and the scope-key re-wrap store (<see cref="IKekKeyedRewrapStore"/>) over the shared PostgreSQL data source (TryAdd). The host
    /// calls this only when the secret store is enabled. Needs a <c>NpgsqlDataSource</c>, an <c>ITransactionalAuditLog</c> and a
    /// <see cref="TimeProvider"/> in the container, resolved on first use.
    /// </summary>
    public static IServiceCollection AddBazaarSecretsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAgentRegistry>(sp => new PostgresAgentRegistry(
            sp.GetRequiredService<NpgsqlDataSource>(),
            (ITransactionalAuditLog)sp.GetRequiredService(typeof(ITransactionalAuditLog)),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ISecretRecordRepository>(sp => new PostgresSecretRecordRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        // The scope data keys as a KEK re-wrap target (doc 48 section 10): the credential broker's secret-scope-key rotation class needs it.
        services.TryAddSingleton<IKekKeyedRewrapStore>(sp => new PostgresSecretScopeKeyRewrapStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
