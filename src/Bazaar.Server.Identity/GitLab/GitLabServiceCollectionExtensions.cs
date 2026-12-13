using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Identity.GitLab;

/// <summary>Registers the host-side GitLab token port (doc 14, "GitLab access tokens").</summary>
public static class GitLabServiceCollectionExtensions
{
    /// <summary>
    /// Registers the lease scope and <see cref="IGitLabTokenPort"/> (TryAdd). The key store is the Identity Postgres provider's to bind over the secret store
    /// (<c>AddBazaarPostgresGitHubAppKeys</c>); with none bound the unavailable store serves, so a host without secrets starts and fails closed when a token is requested.
    /// </summary>
    public static IServiceCollection AddBazaarGitLabTokens(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IGitLabKeyStore>(UnavailableGitLabKeyStore.Instance);
        services.TryAddSingleton(sp => new LeaseGitLabProjectScope(sp.GetRequiredService<ICredentialLeaseStore>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IGitLabTokenPort>(sp => new GitLabTokenPort(
            sp.GetRequiredService<IGitLabKeyStore>(),
            sp.GetRequiredService<LeaseGitLabProjectScope>(),
            sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
