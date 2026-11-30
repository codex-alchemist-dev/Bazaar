using Bazaar.Resilience;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Git.GitLab;

/// <summary>
/// Registration for the GitLab provider (doc 52). It adds <see cref="IForgeProvider"/> and <see cref="IForgeMergeExecutor"/>. The
/// credential seam (<see cref="IGitCredentialSource"/>) is host composition's job (doc 14) and is not registered here.
/// </summary>
public static class GitLabRegistration
{
    /// <summary>The resilience client name.</summary>
    public const string ClientName = "git-gitlab";

    /// <summary>
    /// Adds the GitLab forge provider and merge executor. The HTTP client is a named client (<see cref="ClientName"/>) from the resilience layer
    /// (doc 52, doc 05 "Outbound resilience"), tunable under <c>Bazaar:Resilience:git-gitlab</c>.
    /// </summary>
    public static IServiceCollection AddBazaarGitLab(this IServiceCollection services, Action<GitLabOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new GitLabOptions();
        configure?.Invoke(options);
        services.AddBazaarHttpClient(ClientName, HttpResilienceProfile.Api());

        services.AddSingleton<IForgeProvider>(sp => new GitLabForgeProvider(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName),
            sp.GetRequiredService<IGitCredentialSource>(),
            options,
            sp.GetService<TimeProvider>()));
        services.AddSingleton<IForgeMergeExecutor>(sp => new GitLabMergeExecutor(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName),
            sp.GetRequiredService<IGitCredentialSource>(),
            options,
            sp.GetService<TimeProvider>()));
        return services;
    }
}
