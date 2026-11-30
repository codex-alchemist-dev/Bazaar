using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SleepWake.Postgres;

/// <summary>Registers the durable sleep/wake stores.</summary>
public static class SleepWakePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres schedule and transition stores as <see cref="ISleepScheduleStore"/> and <see cref="ISleepTransitionStore"/>,
    /// replacing an earlier registration of the process-local stores (the sleep/wake component only adds those when none is registered).
    /// Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarSleepWakePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ISleepScheduleStore, PostgresSleepScheduleStore>());
        services.Replace(ServiceDescriptor.Singleton<ISleepTransitionStore, PostgresSleepTransitionStore>());
        return services;
    }
}
