using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingGit.GitHub;

/// <summary>
/// The GitHub provider of the coding git module (Provider). It binds the git workspace engine, the push port, the repository
/// sources and the agent git identity over the GitHub workspace. <see cref="CodingGitHubServiceCollectionExtensions"/> adds them.
/// </summary>
public sealed class CodingGitGitHubComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-git-github",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["coding-workspace", "git", "github", "agent-turns"],
        Provides: ["coding-git:provider:github"],
        Description: "Git engine, push port and repo sources for the coding harness over the git and GitHub modules.",
        Tags: ["coding", "git", "github", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
