using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmTransport;

/// <summary>
/// The manifest for Bazaar.Server.VmTransport (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. AddServices registers nothing: the existing <c>AddBazaar*</c> call in the host still does the work until the switch
/// to component composition lands (follow-up PR), so service registrations are unchanged by this type.
/// </summary>
public sealed class VmTransportComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-transport",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:vm-transport"],
        Description: "Guest transport layer for agent VMs; each hypervisor's transport plugs in beneath it.",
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
