using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingWorkspace.GitHub;

/// <summary>
/// The GitHub provider of the coding workspace. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class CodingWorkspaceGitHubComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-workspace-github",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["feature:coding-workspace-github"],
        Description: "GitHub provider for the coding workspace, linking agent coding tasks to GitHub repositories.",
        Tags: ["coding", "git", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
