using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.AgentSafety.Persistence;
using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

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

        // Without a data source the nonce store is the fail-closed stand-in (owner, 2026-12-06): no nonce is ever accepted.
        services.Replace(ServiceDescriptor.Singleton<INonceStore>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PostgresNonceStore(dataSource, sp.GetService<TimeProvider>())
            : new UnavailableNonceStore(SafetyStoreDegradation.Report(sp, "nonce-store"))));
        services.Replace(ServiceDescriptor.Singleton<IContainmentRecordStore>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PostgresContainmentRecordStore(dataSource)
            : new UnavailableContainmentRecordStore(AgentSafetyDegradation.Report(sp, "containment-records"))));
        return services;
    }
}
