using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingPermissions;

/// <summary>The coding-permissions component (Feature). It registers no services; <see cref="CodingPermissionsModule"/> composes the gate.</summary>
public sealed class CodingPermissionsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-permissions",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["security"],
        Provides: ["coding-permissions:gate"],
        Description: "Permission gate for agent coding actions. Decides which edits, runs and pushes an agent may make.",
        Tags: ["coding", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);

        // The permission snapshot source (doc 17). Without a session-taint reader it reports no snapshot, so the agent sees nothing extra.
        services.TryAddSingleton<IPermissionSnapshotSource>(sp => new PermissionSnapshotProvider(
            sp.GetService<IAgentSessionTaintReader>(),
            sp.GetService<IAgentSessionDirectory>(),
            sp.GetService<CapabilityRegistry>(),
            sp.GetService<IToolPolicyEngine>(),
            sp.GetService<IGrantedApprovalReader>(),
            sp.GetService<TimeProvider>()));
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
