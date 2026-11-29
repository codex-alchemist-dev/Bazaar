using Bazaar.Server.GcReactions.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.GcReactions.Postgres;

/// <summary>Registers the Postgres reaction store for the GC reactions component.</summary>
public static class GcReactionsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgGcReactionStore"/> as <see cref="IGcReactionStore"/> (TryAdd). The component's handlers need it, so the
    /// host calls this next to the component. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarGcReactionsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGcReactionStore>(sp => new PgGcReactionStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
