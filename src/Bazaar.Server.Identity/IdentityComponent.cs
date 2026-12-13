using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.GitLab;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Retirement;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Souls.Retirement;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Identity;

/// <summary>
/// The Identity Service as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md). It owns the credential lease store, the lease
/// service and the identity options. The Postgres stores and the KEK providers are separate provider components.
/// </summary>
/// <remarks>
/// The component binds the audit sink (the shared audit log) and the owner approval queue (Tier 2 requests are filed through
/// <c>IOwnerApprovalEnqueuer</c>). The credential directory comes from the Identity Postgres provider. The host still supplies
/// <c>IAgentStateReader</c>; resolving <c>IIdentityService</c> fails until the directory, the audit log and the state reader exist, and a
/// Tier 2 request is denied while no approval store is wired.
/// </remarks>
public sealed class IdentityComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["audit", "security", "degradation"],
        Provides: ["feature:identity"],
        Description: "Identity Service: the credential lease store, lease service and identity options, with KEK and Postgres providers kept separate.",
        Tags: ["identity", "secrets"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<IPassportRevoker>("passport-revoker"),
            ModuleProbe.Resolves<ITokenRevoker>("token-revoker"));
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarIdentityLeases();

        // Soul retirement ports (docs/design/07, "Retirement"). Factories resolve the Identity-owned dependencies on
        // first use, so a missing dependency fails loudly instead of resolving to a stand-in.
        services.TryAddSingleton<IPassportRevoker>(sp => new PassportRevoker(sp.GetRequiredService<ICredentialLeaseStore>()));
        services.TryAddSingleton<ITokenRevoker>(sp => new TokenRevoker(sp.GetRequiredService<IIdentityService>()));
        services.AddBazaarGitHubAppTokens();
        services.AddBazaarGitLabTokens();
        services.AddIdentitySecretGrant();
    }
}
