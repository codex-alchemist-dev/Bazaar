using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Hive.Approvals;

/// <summary>
/// The adapter between the Hive grant approvals port and the owner approvals service. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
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
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
