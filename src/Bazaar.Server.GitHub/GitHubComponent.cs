using Bazaar.Server.GitHub.Tools;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.GitHub;

/// <summary>
/// The GitHub forge provider (doc 21) as a Bazaar Component. It owns no migration namespace yet: the <c>github_*</c> tables arrive
/// with the ingress and PR service work packages. Host composition lists it in the component set and the kernel calls
/// <see cref="AddServices"/>.
/// </summary>
public sealed class GitHubComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "github",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["git", "git-github", "reader-sessions"],
        SoftDependsOn: ["identity", "secrets", "verification", "ryusei", "degradation"],
        Provides: ["feature:github", "forge:github"],
        Description: "GitHub forge integration for pull requests and merges, using GitHub App identity.",
        Tags: ["git", "integration"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, GitHubEndpoints>();
        services.AddModuleHealth(Manifest);
        services.AddBazaarGitHub(configuration).AddBazaarGitHubAgentTools(configuration);
    }
}
