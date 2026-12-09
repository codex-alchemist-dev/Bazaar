using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Git.GitHub;

/// <summary>The GitHub forge provider as a Bazaar Component (doc 52). It needs the <c>git</c> component and adds no other dependency.</summary>
public sealed class GitHubComponent : ICdaxModule
{
    public const string ComponentId = "git-github";

    public ComponentManifest Manifest { get; } = new(
        Id: ComponentId,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["git"],
        Provides: ["git:forge:github"],
        Description: "Connects GitHub as a git forge for repositories and pull requests.",
        Tags: ["git", "forge"]);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarGitHub(o => o.BaseUrl = GitHubEndpointSettings.ParseApiBaseAddress(configuration[GitHubEndpointSettings.ApiBaseAddressKey]));
    }
}
