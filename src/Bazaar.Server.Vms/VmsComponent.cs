using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Retirement;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Vms;

/// <summary>
/// The manifest for Bazaar.Server.Vms (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. AddServices registers only <see cref="IVmDiskRetirer"/>, resolved from the <see cref="VmLifecycleService"/> that the
/// backend composition registers, so a missing lifecycle service fails loudly at resolve time. The existing <c>AddBazaar*</c> call in the
/// host still does the rest of the work until the switch to component composition lands (follow-up PR).
/// </summary>
public sealed class VmsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:vms"],
        Description: "Agent VM feature: the lifecycle service that starts and retires agents' virtual machines, including their disks.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<IVmDiskRetirer>(sp => new VmDiskRetirer(sp.GetRequiredService<VmLifecycleService>()));
    }
}
