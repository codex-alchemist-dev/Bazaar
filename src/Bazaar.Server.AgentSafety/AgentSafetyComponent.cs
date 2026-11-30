using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AgentSafety;

/// <summary>The agent safety component manifest. The host composes this project through AgentSafetyModule; this class declares the manifest and registers nothing.</summary>
public sealed class AgentSafetyComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "agent-safety",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["security", "identity", "audit", "approvals"],
        SoftDependsOn: ["vm-egress", "vm-mounts", "vms"],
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
    }
}
