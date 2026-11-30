using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.HardwareProbe.Linux;

/// <summary>
/// The Linux hardware facet provider as a Bazaar Component (doc 74 section 4). Depends on <c>hardware-probe</c> only. On another OS it
/// reports <see cref="ProbeApplicability.NotApplicable"/> and contributes nothing, which is not an error and not a selection.
/// </summary>
public sealed class HardwareProbeLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hardware-probe-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["hardware-probe"],
        Provides: ["feature:hardware-probe-linux"],
        EnabledByDefault: false,
        Description: "Linux hardware facts for the hardware probe: /proc, /sys, lspci, DRM sysfs, nvidia-smi, /dev/kvm and NPU accel nodes.",
        Tags: ["hardware", "provider", "linux"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IHostFileReader, SystemHostFileReader>();
        services.TryAddSingleton<IProcessRunner, SystemProcessRunner>();
        services.AddSingleton<IHardwareFacetProvider>(sp =>
            new LinuxHardwareProvider(sp.GetRequiredService<IHostFileReader>(), sp.GetRequiredService<IProcessRunner>(), OperatingSystem.IsLinux()));
    }
}
