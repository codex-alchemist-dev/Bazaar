using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.HardwareProbe.Windows;

/// <summary>
/// The Windows hardware facet provider as a Bazaar Component (doc 74 section 4). Depends on <c>hardware-probe</c> only. On another OS it
/// is <see cref="ProbeApplicability.NotApplicable"/> and contributes nothing. This project holds no Windows-only API: the reads go
/// through <see cref="IWindowsHardwareSource"/>.
/// </summary>
public sealed class HardwareProbeWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hardware-probe-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["hardware-probe"],
        Provides: ["feature:hardware-probe-windows"],
        EnabledByDefault: false,
        Description: "Windows hardware facts for the hardware probe: WMI, the registry VRAM value, Hyper-V state, disks, adapters, battery and NPU enumeration.",
        Tags: ["hardware", "provider", "windows"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IProcessRunner, WindowsProcessRunner>();
        services.TryAddSingleton<IWindowsHardwareSource>(sp => new PowerShellWindowsSource(sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<IHardwareFacetProvider>(sp => new WindowsHardwareProvider(sp.GetRequiredService<IWindowsHardwareSource>(), OperatingSystem.IsWindows()));
    }
}
