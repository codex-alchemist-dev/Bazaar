using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Approvals;

/// <summary>
/// The manifest for Bazaar.Server.VmEgress.Approvals (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. AddServices registers nothing: the existing host call still does the work until the switch to component
/// composition lands (follow-up PR), so service registrations are unchanged by this type.
/// </summary>
public sealed class VmEgressApprovalsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress-approvals",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        // Hard: the approval gate records every growth decision in the audit log, so it has nothing useful to do without it.
        DependsOn: ["audit"],
        Provides: ["feature:vm-egress-approvals"],
        Description: "Approval flow for agent VM egress requests; the host still registers its services.",
        Tags: ["vm", "approvals"]);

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
