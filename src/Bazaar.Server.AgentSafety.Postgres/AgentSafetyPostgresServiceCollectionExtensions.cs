using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.AgentSafety.Persistence;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AgentSafety.Postgres;

/// <summary>
/// Registers the durable agent safety stores (the release nonce store and the auto-containment record store). They replace the in-memory
/// defaults (TryAdd in the security and agent-safety modules), so the durable stores win whichever component runs first.
/// </summary>
public static class AgentSafetyPostgresServiceCollectionExtensions
{
    /// <summary>Registers the Postgres nonce and containment record stores. Expects the shared <c>NpgsqlDataSource</c> to be registered already.</summary>
    public static IServiceCollection AddBazaarAgentSafetyPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.Replace(ServiceDescriptor.Singleton<INonceStore, PostgresNonceStore>());
        services.Replace(ServiceDescriptor.Singleton<IContainmentRecordStore, PostgresContainmentRecordStore>());
        return services;
    }
}
