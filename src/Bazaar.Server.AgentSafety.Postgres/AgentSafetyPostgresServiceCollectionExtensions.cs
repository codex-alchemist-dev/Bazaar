using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.AgentSafety.Persistence;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.AgentSafety.Postgres;

/// <summary>
/// Registers the durable agent safety stores (the release nonce store and the auto-containment record store). Call it before
/// <c>AddBazaarAgentSafetyModule</c>; the module's in-memory defaults are TryAdds, so these registrations win.
/// </summary>
public static class AgentSafetyPostgresServiceCollectionExtensions
{
    /// <summary>Registers the Postgres nonce and containment record stores. Expects the shared <c>NpgsqlDataSource</c> to be registered already.</summary>
    public static IServiceCollection AddBazaarAgentSafetyPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<INonceStore, PostgresNonceStore>();
        services.TryAddSingleton<IContainmentRecordStore, PostgresContainmentRecordStore>();
        return services;
    }
}
