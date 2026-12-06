using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SleepWake.ActivationProxy;

/// <summary>
/// The managed loopback relay provider for sleep/wake (docs/design/75-watchdog-and-sleep-wake.md section 5.4). A plain module: the
/// SleepWake coordinator receives every registered <see cref="IActivationProvider"/>. It runs on every OS and is first tested on
/// Windows, the first supported host.
/// </summary>
public sealed class ActivationProxyComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sleep-wake-activation-proxy",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sleep-wake"],
        Provides: ["activation:relay"],
        EnabledByDefault: false,
        Description: "Sleep/wake activation provider: a managed loopback relay that wakes a sleeping service on its first connection.",
        Tags: ["health", "sleep", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        // The relay is built lazily against the coordinator, which itself receives this provider.
        services.AddSingleton(sp => new RelayActivationProvider(
            () => sp.GetRequiredService<ISleepCoordinator>(),
            () => sp.GetRequiredService<ISleepStateReader>(),
            () => sp.GetService<IActivityReporter>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            WakeTimeout(configuration)));
        services.AddSingleton<IActivationProvider>(sp => sp.GetRequiredService<RelayActivationProvider>());
    }

    /// <summary>The wake timeout the SleepWake module uses (<c>Bazaar:SleepWake:WakeTimeoutSeconds</c>, 30 by default), so the relay never holds a connection longer than a wake may take.</summary>
    internal static TimeSpan WakeTimeout(IConfiguration configuration) =>
        TimeSpan.FromSeconds(
            int.TryParse(configuration[SleepWakeSettingNames.SectionName + ":WakeTimeoutSeconds"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0
                ? seconds
                : SleepWakeSettingNames.DefaultWakeTimeoutSeconds);
}
