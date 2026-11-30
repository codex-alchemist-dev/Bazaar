using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmDensity.Windows;

/// <summary>
/// The manifest for Bazaar.Server.VmDensity.Windows (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. AddServices registers nothing: the existing <c>AddBazaar*</c> call in the host still does the work until the switch
/// to component composition lands (follow-up PR), so service registrations are unchanged by this type.
/// </summary>
public sealed class VmDensityWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-density-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["vm-density"],
        Provides: ["feature:vm-density-windows"],
        Description: "Windows identity for the VM density governor; the host's existing registration still does the work.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
