using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Git.GitLab;

/// <summary>The GitLab forge provider as a Bazaar Component (doc 52). It needs the <c>git</c> component. The Identity Service is a soft dependency: it serves the access tokens, and without it every GitLab lease is refused.</summary>
public sealed class GitLabComponent : ICdaxModule
{
    public const string ComponentId = "git-gitlab";

    public ComponentManifest Manifest { get; } = new(
        Id: ComponentId,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["git"],
        SoftDependsOn: ["identity"],
        Provides: ["git:forge:gitlab"],
        Description: "Connects GitLab as a git forge for repositories and merge requests.",
        Tags: ["git", "forge"]);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarGitLab();
    }
}
