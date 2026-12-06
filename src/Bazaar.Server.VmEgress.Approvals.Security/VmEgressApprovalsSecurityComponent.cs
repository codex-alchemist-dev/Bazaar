using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Approvals.Security;

/// <summary>
/// The VM egress approvals security adapter component. It binds the egress approval port and taint reader to the security module's approvals
/// service and session taint (<c>AddBazaarVmEgressApprovalsSecurity</c>), order-independent with <c>vm-egress-approvals</c>.
/// </summary>
public sealed class VmEgressApprovalsSecurityComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress-approvals-security",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        // Without security there is no approvals service: filing and consuming an egress approval throw PartUnavailableException, so the gate denies.
        SoftDependsOn: ["security"],
        Provides: ["feature:vm-egress-approvals-security"],
        Description: "Security adapter that links VM egress approvals to the security policy.",
        Tags: ["vm", "approvals", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmEgressApprovalsSecurity();
    }
}
