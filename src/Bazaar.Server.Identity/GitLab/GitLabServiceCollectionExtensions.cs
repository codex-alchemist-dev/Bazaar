using Bazaar.Secrets;
using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Identity.GitLab;

/// <summary>Registers the host-side GitLab token port (doc 14, "GitLab access tokens").</summary>
public static class GitLabServiceCollectionExtensions
{
    /// <summary>
    /// Registers the secret-store key store, the lease scope and <see cref="IGitLabTokenPort"/> (TryAdd). The dependencies
    /// (<see cref="ISecretStore"/>, <see cref="ICredentialLeaseStore"/>) resolve lazily, so a host without them starts and fails closed when a token is requested.
    /// </summary>
    public static IServiceCollection AddBazaarGitLabTokens(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IGitLabKeyStore>(sp => new SecretStoreGitLabKeyStore(sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new LeaseGitLabProjectScope(sp.GetRequiredService<ICredentialLeaseStore>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IGitLabTokenPort>(sp => new GitLabTokenPort(
            sp.GetRequiredService<IGitLabKeyStore>(),
            sp.GetRequiredService<LeaseGitLabProjectScope>(),
            sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
