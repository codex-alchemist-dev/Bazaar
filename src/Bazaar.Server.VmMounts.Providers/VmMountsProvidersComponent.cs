using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmMounts.Providers;

/// <summary>
/// The manifest for Bazaar.Server.VmMounts.Providers (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. AddServices registers nothing: the existing host call still does the work until the switch to component
/// composition lands (follow-up PR), so service registrations are unchanged by this type.
/// </summary>
public sealed class VmMountsProvidersComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-mounts-providers",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        SoftDependsOn: ["security", "vm-mounts", "vm-transport"],
        Provides: ["feature:vm-mounts-providers"],
        Description: "Mount providers for VM folder shares; the host still registers its services.",
        Tags: ["vm", "storage"]);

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
