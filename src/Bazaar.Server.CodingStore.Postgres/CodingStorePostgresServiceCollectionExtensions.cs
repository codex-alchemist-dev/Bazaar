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
        // matter); the in-process sinks otherwise, which is for tests only. A host that registers its own trace first keeps it.
        services.AddBazaarCodingTraceSinks();
        services.TryAddSingleton<IToolCallTrace>(sp => sp.GetService<NpgsqlDataSource>() is null
            ? sp.GetRequiredService<InProcessToolCallTrace>()
            : new ToolCallLogTrace(sp.GetRequiredService<IToolCallLog>()));
        services.TryAddSingleton<ISubagentTrace>(sp => sp.GetService<NpgsqlDataSource>() is null
            ? sp.GetRequiredService<InProcessSubagentTrace>()
            : new ToolCallLogSubagentTrace(sp.GetRequiredService<IToolCallLog>()));
        return services;
    }
}
