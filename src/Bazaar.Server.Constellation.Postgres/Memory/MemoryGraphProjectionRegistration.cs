using Bazaar.Degradation;
using Bazaar.Server.Constellation.Memory.Consolidation;
using Bazaar.Server.Constellation.Memory.GitVault;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>
/// Registers the memory graph (docs/design/constellation-memory-graph.md): the graph store, its audited wrapper, and the
/// <see cref="IMemoryBatchSink"/> decorator that projects each committed memory write into the graph.
/// </summary>
/// <remarks>
/// The Memory module registers the plain Vault sink and never references this project. The decorator is order-independent:
/// it replaces whatever <see cref="IMemoryBatchSink"/> registration exists, and it resolves <see cref="IMemoryVault"/> and the
/// audit log lazily (the audit log is optional: without it the sink refuses graph writes, so nothing is stored unaudited), at first use. So it gives the same sink whether the Memory module registered before or after it. Without a
/// Memory registration, resolving the sink fails at first use, as it did when nothing was registered.
/// </remarks>
public static class MemoryGraphProjectionRegistration
{
    /// <summary>
    /// Adds the graph store, the audited store, the Vault doc index and node reader of the converged graph, and the graph sink
    /// decorator. Call it once, after the component registration.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="vaultId">The Vault whose docs are the graph nodes (<c>Constellation:VaultId</c>), or null for any Vault.</param>
    public static IServiceCollection AddMemoryGraphProjection(this IServiceCollection services, Guid? vaultId = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The durable spool of accepted memory writes, used by the agent memory tools (docs/design/08 section 3).
        services.TryAddSingleton<IMemorySpool>(sp => new PgMemorySpool(sp.GetRequiredService<NpgsqlDataSource>(), (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        // The consolidation lock and the consumed marker (docs/design/08 section 7.1); the module that runs the pass reads them through the ports.
        services.TryAddSingleton<IConsolidationLock>(sp => new PgConsolidationLock(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IConsolidationCursor>(sp => new PgConsolidationCursor(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<Bazaar.Server.Constellation.MemoryInbox.IMemoryInboxStore>(sp => new PgMemoryInboxStore(sp.GetRequiredService<NpgsqlDataSource>(), (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        services.TryAddSingleton<IMemoryGraphStore>(sp => new PgMemoryGraphStore(sp.GetRequiredService<NpgsqlDataSource>(), vaultId));

        // The converged graph (docs/design/constellation-memory-graph.md, "Convergence design"): nodes are Vault docs.
        services.TryAddSingleton<IVaultDocIndex>(sp => new PgVaultDocIndex(sp.GetRequiredService<NpgsqlDataSource>(), vaultId));
        services.TryAddSingleton<IConstellationNodeReader>(sp => new PgConstellationNodeReader(sp.GetRequiredService<NpgsqlDataSource>(), vaultId));
        services.TryAddSingleton(sp => new MemoryGraphDocIdMigrator(sp.GetRequiredService<NpgsqlDataSource>(), vaultId));

        // Every graph change made through the memory path is audited (doc 19). The audit log belongs to the audit module, a soft
        // dependency: without it the audited store resolves to null and the sink gets a store that refuses writes (fail closed,
        // BAZAAR-COMPONENTS.md 4.3). Reads of the graph need no audit entry and keep working.
        services.TryAddSingletonOrNull(
            "constellation-postgres",
            "memory-graph-audit",
            [typeof(IAuditLog)],
            sp => new AuditingMemoryGraphStore(
                sp.GetRequiredService<IMemoryGraphStore>(),
                sp.GetRequiredService<IAuditLog>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System));

        // Writes go to the Vault first; the graph sink then projects them. Both are resolved at first use, so the registration
        // order of the Memory component does not matter. A later Memory registration of the plain sink is a no-op (TryAdd).
        // The Vault index is used when a database is registered; without one (tests, tools) the sink projects without it.
        services.Replace(ServiceDescriptor.Singleton<IMemoryBatchSink>(sp => new MemoryGraphSink(
            sp.GetRequiredService<IMemoryVault>(),
            sp.GetService<AuditingMemoryGraphStore>() as IMemoryGraphStore
                ?? new AuditRequiredMemoryGraphStore(
                    sp.GetRequiredService<IMemoryGraphStore>(),
                    sp.Missing("constellation-postgres", "memory-graph-audit", [typeof(IAuditLog)])
                        ?? new DegradedPart("constellation-postgres", "memory-graph-audit", [nameof(IAuditLog)])),
            sp.GetRequiredService<ILogger<MemoryGraphSink>>(),
            sp.GetService<NpgsqlDataSource>() is not null ? sp.GetRequiredService<IVaultDocIndex>() : null)));
        return services;
    }
}
