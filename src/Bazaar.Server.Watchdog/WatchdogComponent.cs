using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// Watchdog (docs/design/75-watchdog-and-sleep-wake.md section 5.2): services kick in, silence raises events, nothing is ever
/// restarted. SQL is the <c>watchdog</c> migration namespace (<c>Data/Sql/watchdog</c>). The registry is in memory only; persisting
/// the transitions is a later package. Kodo is a soft dependency: it reads this module, this module does not need it.
/// </summary>
public sealed class WatchdogComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: WatchdogSettingNames.ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:watchdog"],
        SoftDependsOn: ["kodo"],
        EnabledByDefault: false,
        Description: "Watchdog: services kick in with their instance id and version; silence raises events. Detects hangs, never restarts anything.",
        Tags: ["health", "watchdog"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = WatchdogOptions.FromConfiguration(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, WatchdogSettingContribution>());

        services.TryAddSingleton(sp =>
        {
            var registry = new WatchdogRegistry(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<WatchdogOptions>(), sp.GetServices<IKickListener>());
            registry.Register(new WatchedServiceDescriptor(WatchdogDetectorLoop.ServiceId, WatchdogSettingNames.ModuleId));
            return registry;
        });
        services.TryAddSingleton<IWatchdogClient>(sp => sp.GetRequiredService<WatchdogRegistry>());
        services.TryAddSingleton<IWatchdogRegistry>(sp => sp.GetRequiredService<WatchdogRegistry>());
        services.TryAddSingleton<IWatchdogSuspension>(sp => sp.GetRequiredService<WatchdogRegistry>());

        // Audit is the one built-in sink. It is registered only when the host provides an audit log.
        services.AddSingleton<IWatchdogEventSink>(sp =>
            sp.GetService<IAuditLog>() is { } audit ? new AuditWatchdogEventSink(audit) : new NullWatchdogEventSink());

        services.TryAddSingleton(sp => new WatchdogDetector(
            sp.GetRequiredService<WatchdogRegistry>(),
            sp.GetServices<IWatchdogEventSink>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<WatchdogOptions>()));
        services.TryAddSingleton<IWatchdogReader>(sp => sp.GetRequiredService<WatchdogDetector>());

        services.TryAddSingleton<IKickTokenValidator, DenyAllKickTokenValidator>();
        services.TryAddSingleton<IKickIngress>(sp => new KickIngress(
            sp.GetRequiredService<IWatchdogClient>(), sp.GetRequiredService<WatchdogRegistry>(), sp.GetRequiredService<IKickTokenValidator>()));

        // The module-specific contract replaces the manifest one for the same module id (doc 46 section 10).
        services.AddSingleton<IModuleHealth>(sp => new WatchdogModuleHealth(
            sp.GetRequiredService<WatchdogRegistry>(), sp.GetRequiredService<WatchdogDetector>()));
        services.AddHostedService<WatchdogDetectorLoop>();
    }
}

/// <summary>Stands in when no audit log is registered, so the sink list is never empty.</summary>
internal sealed class NullWatchdogEventSink : IWatchdogEventSink
{
    public ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct) => ValueTask.CompletedTask;
}
