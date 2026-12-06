using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.SleepWake.Postgres;

/// <summary>Registers the durable sleep/wake stores.</summary>
public static class SleepWakePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres schedule and transition stores as <see cref="ISleepScheduleStore"/> and <see cref="ISleepTransitionStore"/>,
    /// replacing an earlier registration of the refusing defaults (the sleep/wake component only adds those when none is registered).
    /// With no <c>NpgsqlDataSource</c> in the container the stand-ins stay and health names the missing database (owner, 2026-12-06).
    /// </summary>
    public static IServiceCollection AddBazaarSleepWakePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ISleepScheduleStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresSleepScheduleStore(dataSource)
                : new UnavailableSleepScheduleStore(DatabaseDegradation.Report(sp, SleepWakeSettingNames.ModuleId, "schedule-store", "Sleep/Wake Postgres"))));
        services.Replace(ServiceDescriptor.Singleton<ISleepTransitionStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresSleepTransitionStore(dataSource)
                : new UnavailableSleepTransitionStore(DatabaseDegradation.Report(sp, SleepWakeSettingNames.ModuleId, "transition-store", "Sleep/Wake Postgres"))));
        return services;
    }
}
