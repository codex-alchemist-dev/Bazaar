using Bazaar.Server.Identity.Leases;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
        Provides: ["feature:identity"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarIdentityLeases();
    }
}
