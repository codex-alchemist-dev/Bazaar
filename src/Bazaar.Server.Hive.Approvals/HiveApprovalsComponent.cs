using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Hive.Approvals;

/// <summary>
/// The adapter between the Hive grant approvals port and the owner approvals service. Registers the owner-queue approvals and the sweeper itself, so switching the component off removes both (BAZAAR-COMPONENTS section 3).
/// </summary>
public sealed class HiveApprovalsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hive-approvals",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["hive"],
        SoftDependsOn: ["read-audit-npgsql", "security"],
        Provides: ["feature:hive-approvals"],
        Description: "Connects Hive Mind grant requests to the owner approvals queue.",
        Tags: ["approvals", "memory"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarHiveGrantApprovals();
    }
}
