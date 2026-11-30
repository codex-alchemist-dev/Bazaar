using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// The manifest for Bazaar.Server.VmEgress (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. AddServices registers nothing: the existing <c>AddBazaar*</c> call in the host still does the work until the switch
/// to component composition lands (follow-up PR), so service registrations are unchanged by this type.
/// </summary>
public sealed class VmEgressComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        // Hard: every egress decision is audited and the module fails closed, so it has nothing useful to do without the audit log.
        DependsOn: ["audit"],
        Provides: ["feature:vm-egress"],
        Description: "Controls outbound network egress from agent VMs, with the enforcer chosen per host platform.",
        Tags: ["vm", "security"]);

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
