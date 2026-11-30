using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Watchdog.Postgres;

/// <summary>Registers the durable watchdog stores.</summary>
public static class WatchdogPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="PostgresWatchdogEventSink"/> as one more <see cref="IWatchdogEventSink"/> (the audit sink stays), and registers the
    /// event reader and the boot store. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarWatchdogPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWatchdogEventSink, PostgresWatchdogEventSink>());
        services.TryAddSingleton<PostgresWatchdogEventReader>();
        services.TryAddSingleton<PostgresWatchdogBootStore>();
        return services;
    }
}
