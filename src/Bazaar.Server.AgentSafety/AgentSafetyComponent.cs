using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AgentSafety;

/// <summary>The agent safety component. It registers the module (AgentSafetyModule: kill switch stores, containment, the startup gate, the wake gate); the durable nonce and containment record stores come from the agent-safety-postgres provider.</summary>
public sealed class AgentSafetyComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "agent-safety",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Without security, identity, audit or approvals the parts that need them fail closed (contain throws, release is denied, wakes
        // are denied, a resume is refused) and the sweepers idle. vm-egress, vm-mounts and vms only widen what a contain can do.
        SoftDependsOn: ["security", "identity", "audit", "approvals", "vm-egress", "vm-mounts", "vms", "degradation"],
        Provides: ["feature:agent-safety"],
        Description: "Agent kill switch and containment. Stops agents on a kill-switch event and gates agent startup.",
        Tags: ["safety", "agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarAgentSafetyModule(configuration);
    }
}
