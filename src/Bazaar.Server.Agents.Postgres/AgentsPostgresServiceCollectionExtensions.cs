using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Recovery;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.SoulProfile;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>Registers the Postgres stores of the agent runtime (doc 06).</summary>
public static class AgentsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres-backed stores behind the agent runtime's ports (TryAdd): the agent, lease, inbox, turn and turn step
    /// stores, lease recovery, the session taint store, the crash markers and the tool grants. The
    /// concrete repositories are registered too, because the in-transaction inbox enqueue is a static method of
    /// <see cref="InboxRepository"/>. Needs an <see cref="NpgsqlDataSource"/> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarAgentsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<AgentRepository>();
        services.TryAddSingleton<LeaseRepository>();
        services.TryAddSingleton<InboxRepository>();
        services.TryAddSingleton(sp => new TurnRepository(sp.GetRequiredService<NpgsqlDataSource>(), (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        services.TryAddSingleton(sp => new TurnStepRepository(sp.GetRequiredService<NpgsqlDataSource>(), (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        services.TryAddSingleton<IAgentStore>(sp => sp.GetRequiredService<AgentRepository>());
        services.TryAddSingleton<IAgentRoleWriter>(sp => sp.GetRequiredService<AgentRepository>());
        services.TryAddSingleton<ILeaseStore>(sp => sp.GetRequiredService<LeaseRepository>());
        services.TryAddSingleton<IInboxStore>(sp => sp.GetRequiredService<InboxRepository>());
        services.TryAddSingleton<ITurnStore>(sp => sp.GetRequiredService<TurnRepository>());
        services.TryAddSingleton<ITurnStepStore>(sp => sp.GetRequiredService<TurnStepRepository>());

        // A concrete implementation type, not a factory: TryAddEnumerable skips a second registration of the same type, while a factory
        // registration made twice (the host and a component both call this) throws "indistinguishable" at host start.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGcMessageUseSource, InboxMessageUseSource>());

        services.TryAddSingleton<AgentLeaseRecovery>();
        services.TryAddSingleton<IAgentLeaseRecovery>(sp => sp.GetRequiredService<AgentLeaseRecovery>());

        services.TryAddSingleton<ISessionTaintStore>(sp => new PostgresSessionTaintStore(sp.GetRequiredService<NpgsqlDataSource>(), (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        services.TryAddSingleton<IInFlightCallStore, PostgresInFlightCallStore>();
        services.TryAddSingleton(sp => new PostgresAgentToolGrants(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IAgentLastGcSource>(sp => new PostgresAgentLastGcSource(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IAgentToolGrants>(sp => sp.GetRequiredService<PostgresAgentToolGrants>());
        services.TryAddSingleton<IAgentToolGrantWriter>(sp => sp.GetRequiredService<PostgresAgentToolGrants>());
        // Default read-only tool grants for agents with none (operator setting Bazaar:Agents:DefaultToolGrants, doc 06 PROPOSED).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, DefaultToolGrantService>());
        return services;
    }

    /// <summary>
    /// Registers the agent identity reader (display name, role and model label) that the profile route reads, over the agent store (TryAdd).
    /// Needs an <see cref="NpgsqlDataSource"/> in the container, resolved on first use.
    /// </summary>
    public static IServiceCollection AddBazaarAgentIdentityReaderPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAgentIdentityReader>(sp => new AgentRepositoryIdentityReader(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
