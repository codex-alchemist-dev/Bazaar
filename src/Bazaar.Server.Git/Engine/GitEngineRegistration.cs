using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Git;

public static class GitEngineRegistration
{
    /// <summary>
    /// Registers the Git history reader and its <see cref="RepoLocks"/> (doc 52). The git contract, <see cref="IGitProvider"/>,
    /// is provided by the LibGit2 provider project, not by this module. Existing registrations win (TryAdd).
    /// </summary>
    public static IServiceCollection AddBazaarGitEngine(this IServiceCollection services, Action<GitEngineOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.AddOptions<GitEngineOptions>().Configure(configure);
        services.TryAddSingleton(static sp => new RepoLocks(sp.GetRequiredService<IOptions<GitEngineOptions>>().Value.RepoLockTimeout));
        services.TryAddSingleton<IGitHistoryReader>(static sp => new LibGit2HistoryReader(
            sp.GetRequiredService<IOptions<GitEngineOptions>>().Value,
            sp.GetRequiredService<RepoLocks>()));
        return services;
    }
}
