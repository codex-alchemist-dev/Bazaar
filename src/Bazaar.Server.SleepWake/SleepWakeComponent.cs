using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Watchdog;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// SleepWake (docs/design/75-watchdog-and-sleep-wake.md section 5.3): idle services stop, a defined trigger wakes them. Off until
/// <c>sleepwake.enabled</c> is turned on. SQL is the <c>sleep_wake</c> migration namespace (<c>Data/Sql/sleep_wake</c>). Live state is in
/// memory; the in-memory schedule and transition stores ship, and a Postgres store over those tables follows. Activation providers are
/// plain modules: the coordinator receives every registered <see cref="IActivationProvider"/>. Watchdog and Kodo are soft edges.
/// </summary>
public sealed class SleepWakeComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: SleepWakeSettingNames.ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:sleep-wake"],
        SoftDependsOn: ["watchdog", "kodo", "degradation"],
        EnabledByDefault: false,
        Description: "Sleep/wake: idle services stop to free memory and VRAM, and a defined trigger wakes them on demand.",
        Tags: ["health", "sleep"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        services.TryAddSingleton(SleepWakeOptions.FromConfiguration(configuration));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, SleepWakeSettingContribution>());
        // No database, no schedule or transition history: the stand-ins refuse writes (a transition record that cannot be written is
        // counted as a sink failure, never fatal) and read empty, and health names the missing database until the Postgres provider
        // replaces them (owner, 2026-12-06). The Session*Store classes are test fakes only. Live sleep state stays in memory (doc 75).
        services.TryAddSingleton<ISleepTransitionStore>(sp => new UnavailableSleepTransitionStore(
            DatabaseDegradation.Report(sp, SleepWakeSettingNames.ModuleId, "transition-store", "Sleep/Wake Postgres")));
        services.TryAddSingleton<ISleepScheduleStore>(sp => new UnavailableSleepScheduleStore(
            DatabaseDegradation.Report(sp, SleepWakeSettingNames.ModuleId, "schedule-store", "Sleep/Wake Postgres")));

        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<SleepWakeOptions>();
            var coordinator = new SleepCoordinator(
                sp.GetRequiredService<TimeProvider>(),
                options,
                sp.GetRequiredService<ISleepTransitionStore>(),
                sp.GetServices<ISleepable>(),
                sp.GetServices<ISleepGuard>(),
                sp.GetServices<IActivationProvider>(),
                sp.GetServices<ISleepWakeEventSink>(),
                sp.GetService<IActivationEndpointSource>(),
                sp.GetService<ISleepDependencySource>(),
                sp.GetService<IWatchdogSuspension>(),
                sp.GetService<IWatchdogReader>());
            foreach (var profile in sp.GetServices<SleepProfile>())
            {
                coordinator.Register(profile);
            }

            // Watchdog is a soft edge: with it installed, the loop is watched like every other loop (doc 75 section 9).
            sp.GetService<IWatchdogRegistry>()?.Register(new WatchedServiceDescriptor(
                SleepWakeLoop.ServiceId, SleepWakeSettingNames.ModuleId,
                KickIntervalSeconds: options.ScheduleTickSeconds, TimeoutSeconds: Math.Max(60, 3 * options.ScheduleTickSeconds)));
            return coordinator;
        });
        services.TryAddSingleton<ISleepCoordinator>(sp => sp.GetRequiredService<SleepCoordinator>());
        services.TryAddSingleton<ISleepRegistry>(sp => sp.GetRequiredService<SleepCoordinator>());
        services.TryAddSingleton<ISleepStateReader>(sp => sp.GetRequiredService<SleepCoordinator>());
        services.TryAddSingleton<IActivityReporter>(sp => sp.GetRequiredService<SleepCoordinator>());

        services.TryAddSingleton(sp => new SleepScheduler(
            sp.GetRequiredService<SleepCoordinator>(), sp.GetRequiredService<ISleepScheduleStore>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<SleepWakeOptions>()));
        services.TryAddSingleton<ISleepPolicyAdmin>(sp => sp.GetRequiredService<SleepScheduler>());

        // Audit is the one built-in sink, registered only when the host provides an audit log.
        services.AddSingleton<ISleepWakeEventSink>(sp =>
            sp.GetService<IAuditLog>() is { } audit ? new AuditSleepWakeEventSink(audit) : new NullSleepWakeEventSink());

        services.AddSingleton<IModuleHealth>(sp => new SleepWakeModuleHealth(
            sp.GetRequiredService<SleepCoordinator>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<SleepWakeOptions>()));
        services.AddHostedService(sp => new SleepWakeLoop(
            sp.GetRequiredService<SleepCoordinator>(), sp.GetRequiredService<SleepScheduler>(), sp.GetRequiredService<SleepWakeOptions>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetService<IWatchdogClient>()));
    }
}

/// <summary>Stands in when no audit log is registered.</summary>
internal sealed class NullSleepWakeEventSink : ISleepWakeEventSink
{
    public ValueTask PublishAsync(SleepWakeEvent evt, CancellationToken ct) => ValueTask.CompletedTask;
}
