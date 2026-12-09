using Bazaar.Resilience;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Community.GitHub;

/// <summary>
/// The GitHub community adapter as a Bazaar Component (docs/design/36, work package 7). The host must also register an
/// <see cref="ICommunityGitHubTokenSource"/> (bridge to IGitHubTokenProvider) and an <see cref="ICommunityPullRequestOpener"/> (bridge to
/// the neutral GitHub forge provider's OpenDraftPrAsync); without them the adapter cannot be built.
/// </summary>
public sealed class CommunityGitHubComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "community-github",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:community-github"],
        // The dispatcher lives in the community component; this adapter is only useful beside it, but loads without it.
        SoftDependsOn: ["community"],
        Description: "GitHub adapter for community. The host supplies its token source and pull request opener.",
        Tags: ["community", "git"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarCommunityGitHub();
    }
}

/// <summary>Registration for the GitHub community adapter.</summary>
public static class CommunityGitHubServiceCollectionExtensions
{
    /// <summary>The resilience client name (doc 05 "Outbound resilience"), tunable under <c>Bazaar:Resilience:community-github</c>.</summary>
    public const string HttpClientName = "community-github";

    /// <summary>Registers the adapter, the default footer check and the HTTP API. Everything uses TryAdd, so a host can override any piece.</summary>
    public static IServiceCollection AddBazaarCommunityGitHub(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddBazaarHttpClient(HttpClientName, HttpResilienceProfile.Api());
        services.TryAddSingleton<ICommunityFooterCheck, DefaultCommunityFooterCheck>();
        services.TryAddSingleton<ICommunityGitHubApi>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName);
            client.BaseAddress = GitHubEndpointSettings.ParseApiBaseAddress(sp.GetService<IConfiguration>()?[GitHubEndpointSettings.ApiBaseAddressKey]);
            return new HttpCommunityGitHubApi(client, sp.GetRequiredService<ICommunityGitHubTokenSource>());
        });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICommunityAdapter, GitHubCommunityAdapter>());
        return services;
    }
}
