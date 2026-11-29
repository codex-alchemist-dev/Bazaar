using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingWorkspace.GitHub;

/// <summary>Registration for the GitHub provider of the coding workspace.</summary>
public static class CodingWorkspaceGitHubServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="GitHubCodingRepoNameRules"/> as the <see cref="ICodingRepoNameRules"/>. This is a plain Add, not TryAdd:
    /// the neutral default is registered with TryAdd, so this provider wins whatever the registration order is.
    /// </summary>
    public static IServiceCollection AddBazaarCodingWorkspaceGitHub(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ICodingRepoNameRules, GitHubCodingRepoNameRules>();
        return services;
    }
}
