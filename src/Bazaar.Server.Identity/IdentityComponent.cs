using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Retirement;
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
/// The host registered none of these before this component existed, so nothing moved out of the host. The host still supplies
/// <c>IAgentStateReader</c>, <c>ICredentialDirectory</c> and <c>IIdentityAudit</c>; resolving <c>IIdentityService</c> fails until it does.
/// </remarks>
public sealed class IdentityComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:identity"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarIdentityLeases();

        // Soul retirement ports (docs/design/07, "Retirement"). Factories resolve the Identity-owned dependencies on
        // first use, so a missing dependency fails loudly instead of resolving to a stand-in.
        services.TryAddSingleton<IPassportRevoker>(sp => new PassportRevoker(sp.GetRequiredService<ICredentialLeaseStore>()));
        services.TryAddSingleton<ITokenRevoker>(sp => new TokenRevoker(sp.GetRequiredService<IIdentityService>()));
        services.AddBazaarGitHubAppTokens();
        services.AddIdentitySecretGrant();
    }
}
