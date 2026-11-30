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
        Provides: ["coding-git:provider:github"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
