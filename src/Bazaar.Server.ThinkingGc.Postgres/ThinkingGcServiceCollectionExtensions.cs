using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.ThinkingGc.Postgres;

/// <summary>Registers the Postgres store and lookup for the Thinking GC module.</summary>
public static class ThinkingGcPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ThinkingGcStore"/> as <see cref="IThinkingGcStore"/> and <see cref="ThinkingGcLookup"/> as
    /// <see cref="IThinkingGcLookup"/> (TryAdd). Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarThinkingGcPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(sp => new ThinkingGcStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IThinkingGcStore>(sp => sp.GetRequiredService<ThinkingGcStore>());
        services.TryAddSingleton<IThinkingGcLookup>(sp => new ThinkingGcLookup(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
