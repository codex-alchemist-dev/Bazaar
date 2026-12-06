using Bazaar.Server.Gc.Archive.Postgres;
using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Labels;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Shadow;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Gc.Skimmer.Postgres;

/// <summary>Registers the GC side of the Skimmer shadow gate.</summary>
public static class GcSkimmerServiceCollectionExtensions
{
    /// <summary>
    /// Adds the message source and the hosted consumers. The host supplies <c>NpgsqlDataSource</c>, <c>IGcNotificationSource</c>,
    /// <c>IGcMessageTextSource</c>, <c>IShadowAgentDirectory</c>, <c>ShadowConsumer</c> and <see cref="GcShadowConsumerOptions"/>.
    /// </summary>
    public static IServiceCollection AddGcShadowConsumers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IShadowCriticalSource>(sp => new PgShadowCriticalSource(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IShadowOutcomeSource>(sp => new PgShadowOutcomeSource(sp.GetRequiredService<NpgsqlDataSource>()));
        // The label store comes from the skimmer provider; without it the outcome service writes nothing.
        services.TryAddSingleton(sp => new OutcomeLabelService(sp.GetService<IGateLabelStore>(), sp.GetService<IShadowOutcomeSource>()));
        services.TryAddSingleton<IOverdueDigestSource>(sp => new PgOverdueDigestSource(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IShadowMessageSource, PgShadowMessageSource>();
        services.TryAddSingleton<GcShadowConsumerHost>();
        services.AddHostedService(sp => sp.GetRequiredService<GcShadowConsumerHost>());
        // The forced-wake sweep only acts while live promotion is allowed; with the default mode it just sleeps.
        services.AddHostedService(sp => new ForcedWakeHost(
            sp.GetRequiredService<ForcedWakeSweeper>(),
            sp.GetRequiredService<GcShadowConsumerOptions>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ForcedWakeHost>>(),
            sp.GetService<TimeProvider>()));
        return services;
    }

    /// <summary>
    /// The Postgres side of the <c>gc-skimmer</c> component: the archive bridge (the message text source) and the shadow consumers. The host calls this only when the
    /// component is enabled, next to the component. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarGcSkimmerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddGcArchiveBridge();
        services.AddGcShadowConsumers();
        return services;
    }
}
