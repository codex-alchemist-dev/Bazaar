using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Council.Hosting;

/// <summary>
/// The host-side adapters of the council module (doc 10; doc 40). It declares identity and edges only: the host calls
/// <c>AddBazaarCouncilDecisionVault</c>, <c>AddBazaarCouncilHostAdapters</c> and <c>AddBazaarCouncilSettings</c> from its composition, so
/// this adds no registration of its own.
/// </summary>
public sealed class CouncilHostingComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "council-hosting",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["council", "gc"],
        Provides: ["feature:council-hosting"],
        // The owner queue (IOwnerApprovalEnqueuer) is the security module's port; the owner notifier degrades without it.
        SoftDependsOn: ["vault", "approvals", "security"],
        Description: "Adapters that connect the Council to GC events, the owner queue, settings and the vault.",
        Tags: ["council", "adapter"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
