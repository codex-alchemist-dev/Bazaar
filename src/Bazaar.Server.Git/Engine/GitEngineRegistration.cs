using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Git;

public static class GitEngineRegistration
{
    /// <summary>
    /// Registers the options and the <see cref="RepoLocks"/> that writers and readers share (doc 52). The history reader and the git
    /// contract, <see cref="IGitHistoryReader"/> and <see cref="IGitProvider"/>, are provided by the LibGit2 provider project, which
    /// the host composes with these locks. Existing registrations win (TryAdd).
    /// </summary>
    public static IServiceCollection AddBazaarGitEngine(this IServiceCollection services, Action<GitEngineOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        services.AddOptions<GitEngineOptions>().Configure(configure);
        services.TryAddSingleton(static sp => new RepoLocks(sp.GetRequiredService<IOptions<GitEngineOptions>>().Value.RepoLockTimeout));
        return services;
    }
}
