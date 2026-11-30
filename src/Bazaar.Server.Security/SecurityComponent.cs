using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Credentials;
using Bazaar.Server.Security.Policy;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Security;

/// <summary>
/// Security (docs/design/15-security-model.md) as a Bazaar Component: the owner approvals store and service, the approvals read port
/// of the web admin, the leased credential matcher and its secret grant, and the agent tool policy engine with session taint.
/// Host composition is the only caller of <see cref="AddServices"/>. Every registration is TryAdd except the secret policy wrap, as
/// before the move, so a registration the host makes first still wins.
/// </summary>
public sealed class SecurityComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "security",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:security"],
        // The ward reports denials only when psych-ward is there; audit anchoring needs the audit log and is off by default.
        SoftDependsOn: ["psych-ward", "audit"],
        Description: "Owner approvals, the leased credential matcher, the agent tool policy engine and session taint tracking.",
        Tags: ["security", "approvals"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The host registers the secret store and ISecretPolicy before components run, so the grant wrap below sees them.
        services.AddSecretStoreLeasedCredentialValues();
        services.AddLeasedCredentialMatcher();
        services.AddBazaarOwnerApprovals();
        services.AddBazaarAdminApprovalSource();
        services.AddLeaseMatcherSecretGrant();
        services.AddAgentToolPolicyAndTaint();
    }
}
