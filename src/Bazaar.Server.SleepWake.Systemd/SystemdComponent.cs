using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SleepWake.Systemd;

/// <summary>
/// The Linux socket-unit provider for sleep/wake (docs/design/75-watchdog-and-sleep-wake.md section 5.4): unit text and an
/// availability probe. A plain module; the SleepWake coordinator receives every registered <see cref="IActivationProvider"/>.
/// Unusable on an unprivileged host, so the relay provider is used there (doc 75 Q6 and Q10).
/// </summary>
public sealed class SystemdComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sleep-wake-systemd",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sleep-wake"],
        Provides: ["activation:socket-unit"],
        EnabledByDefault: false,
        Description: "Sleep/wake activation provider: systemd socket units in the socket-proxyd shape. Unit text and an availability probe only.",
        Tags: ["health", "sleep", "provider", "linux"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<ISystemdEnvironment, HostSystemdEnvironment>();
        services.AddSingleton<IActivationProvider>(sp => new SystemdActivationProvider(
            sp.GetRequiredService<ISystemdEnvironment>(), sp.GetService<ISystemdUnitSink>()));
    }
}
