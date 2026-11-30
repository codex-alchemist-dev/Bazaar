using Bazaar.Resilience;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Git.GitHub;

/// <summary>
/// Registration for the GitHub provider (doc 52). It adds <see cref="IForgeProvider"/>, <see cref="IForgeMergeExecutor"/> and the GitHub-only <see cref="IGitHubEventsSource"/>. The
/// credential seam (<see cref="IGitCredentialSource"/>) is host composition's job (doc 14) and is not registered here.
/// </summary>
public static class GitHubRegistration
{
    /// <summary>The resilience client name.</summary>
    public const string ClientName = "git-github";

    /// <summary>
    /// Adds the GitHub forge provider, merge executor and events source. The HTTP client is a named client (<see cref="ClientName"/>) from the resilience layer
    /// (doc 52, doc 05 "Outbound resilience"): timeouts, jittered retries of safe calls, a breaker and a concurrency cap, tunable under
    /// <c>Bazaar:Resilience:git-github</c>.
    /// </summary>
    public static IServiceCollection AddBazaarGitHub(this IServiceCollection services, Action<GitHubOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new GitHubOptions();
        configure?.Invoke(options);
        services.AddBazaarHttpClient(ClientName, HttpResilienceProfile.Api());

        services.AddSingleton<IForgeProvider>(sp => new GitHubForgeProvider(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName),
            sp.GetRequiredService<IGitCredentialSource>(),
            options,
            sp.GetService<TimeProvider>()));
        services.AddSingleton<IForgeMergeExecutor>(sp => new GitHubMergeExecutor(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName),
            sp.GetRequiredService<IGitCredentialSource>(),
            options,
            sp.GetService<TimeProvider>()));
        services.AddSingleton<IGitHubEventsSource>(sp => new GitHubEventsSource(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName),
            sp.GetRequiredService<IGitCredentialSource>(),
            options,
            sp.GetService<TimeProvider>()));
        return services;
    }
}
