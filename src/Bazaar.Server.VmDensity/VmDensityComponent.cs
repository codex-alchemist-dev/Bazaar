using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmDensity.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmDensity;

/// <summary>
/// The VM density governor as a Bazaar Component (docs/design/59 section 8). Registers the options (<c>Bazaar:VmDensity</c>) and the
/// <see cref="IDensityGovernor"/>. The host adapts <see cref="IHostMemoryProbe"/>, <see cref="IDensityVmDirectory"/> and
/// <see cref="IDensityVmControl"/> onto the platform and the VM lifecycle service. Density control is an optimisation, not a security
/// control: with any of those three missing the governor admits every start.
/// </summary>
public sealed class VmDensityComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-density",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["vm-density:governor"],
        SoftDependsOn: ["vms"],
        Description: "VM density governor that admits or delays agent VM starts based on host memory; an optimisation, not a security control.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<VmDensityOptions>().Bind(configuration.GetSection(VmDensityOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDensityGovernor, DensityGovernor>();
        // Nothing reads per-VM activity yet, so the default reads nothing and every VM counts as busy (doc 59 section 8, PROPOSED).
        services.TryAddSingleton<IVmActivityReader, UnreadableVmActivityReader>();
    }
}
