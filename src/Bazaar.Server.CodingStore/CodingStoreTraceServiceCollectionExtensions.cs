using Bazaar.Server.CodingPermissions;
using Bazaar.Server.Subagents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingStore;

/// <summary>Registration for the in-process trace sinks (the fallback when no durable store is bound; tests use them).</summary>
public static class CodingStoreTraceServiceCollectionExtensions
{
    /// <summary>
    /// Registers the in-process <c>tool_calls</c> and subagent trace sinks. The durable bindings of <see cref="IToolCallTrace"/> and
    /// <see cref="ISubagentTrace"/> are chosen by the Postgres provider, which falls back to these sinks when no data source is bound.
    /// TryAdd: a registration made first wins.
    /// </summary>
    public static IServiceCollection AddBazaarCodingTraceSinks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<InProcessToolCallTrace>();
        services.TryAddSingleton<InProcessSubagentTrace>();
        return services;
    }
}
