using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ReviewLedger;

/// <summary>
/// The review ledger module (doc 11, peer review capture). Registers its services itself, so the host holds no registration for it.
/// </summary>
public sealed class ReviewLedgerComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "review-ledger",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:review-ledger"],
        SoftDependsOn: ["degradation"],
        Description: "Captures peer review records for agent work, the review side of the reputation system.",
        Tags: ["agents", "audit"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarReviewLedger();
    }
}
