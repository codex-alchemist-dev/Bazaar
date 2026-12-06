using Bazaar.Degradation;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingStore;
using Bazaar.Server.Subagents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.CodingStore.Postgres;

/// <summary>Registration for the coding harness tables (Postgres provider).</summary>
public static class CodingStorePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresToolCallStore"/> (as <see cref="IToolCallLog"/> and <see cref="IToolCallReader"/>) and
    /// <see cref="PostgresCheckRunStore"/> (as <see cref="ICheckRunStore"/>). Needs the shared <see cref="NpgsqlDataSource"/>;
    /// a missing one fails at resolution.
    /// </summary>
    public static IServiceCollection AddBazaarCodingStorePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new PostgresToolCallStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IToolCallLog>(sp => sp.GetRequiredService<PostgresToolCallStore>());
        services.TryAddSingleton<IToolCallReader>(sp => sp.GetRequiredService<PostgresToolCallStore>());
        services.TryAddSingleton<ICheckRunStore>(sp => new PostgresCheckRunStore(sp.GetRequiredService<NpgsqlDataSource>()));

        // Durable traces over tool_calls when a Postgres data source is bound (checked at resolution, so registration order does not
        // matter). With none, fail-closed stand-ins that deny the call or spawn and name the missing source on health (owner,
        // 2026-12-06: no in-memory fallback). A host that registers its own trace first keeps it.
        Type[] needs = [typeof(NpgsqlDataSource)];
        services.TryAddSingletonOrUnavailable<IToolCallTrace>(
            "coding-store", "tool-call-trace", needs,
            sp => new ToolCallLogTrace(sp.GetRequiredService<IToolCallLog>()),
            part => new UnavailableToolCallTrace(part));
        services.TryAddSingletonOrUnavailable<ISubagentTrace>(
            "coding-store", "subagent-trace", needs,
            sp => new ToolCallLogSubagentTrace(sp.GetRequiredService<IToolCallLog>()),
            part => new UnavailableSubagentTrace(part));
        return services;
    }
}
