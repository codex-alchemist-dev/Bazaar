using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingWorkspace;

/// <summary>The coding-workspace component (Feature). It registers no services; <see cref="CodingWorkspaceServiceCollectionExtensions"/> adds them.</summary>
public sealed class CodingWorkspaceComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-workspace",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["coding-git"],
        Provides: ["coding-workspace:tasks"],
        // Without the git service the subagent worktree allocator answers "unavailable" (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        Description: "Coding workspace. Sets up per-task workspaces for agent coding from the operator's coding settings.",
        Tags: ["coding", "agents"]);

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
