using System.Collections.Concurrent;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Git.LibGit2;

/// <summary>
/// Registers the LibGit2 <see cref="IGitHistoryReader"/> (doc 52, doc 19: the Git Solar System reads history through it). The reader
/// finds each repo's clone through <see cref="IGitRepositoryDirectory"/>. When the host registers no directory the reader is not
/// registered, and consumers (the Solar System) treat every repository as unknown.
/// </summary>
/// <remarks>
/// Settings: <c>Bazaar:Git:RemoteName</c> (default <c>origin</c>) names the remote whose branches are listed;
/// <c>Bazaar:Git:HistoryMaxCommits</c> (default 20000) caps one walk. Reads take a per-clone read lock of their own: the reader is
/// read-only and LibGit2 opens a separate handle per call.
/// </remarks>
public sealed class LibGit2HistoryComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "git.libgit2.history",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["git"],
        Provides: ["provider:git-history-libgit2"],
        Description: "Reads git commit history through LibGit2Sharp for the git module.",
        Tags: ["git", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var remote = configuration["Bazaar:Git:RemoteName"] is { Length: > 0 } name ? name : "origin";
        var maxCommits = int.TryParse(configuration["Bazaar:Git:HistoryMaxCommits"], out var cap) && cap > 0 ? cap : 20000;
        services.TryAddSingleton<IGitHistoryReader>(sp =>
        {
            var directory = sp.GetService<IGitRepositoryDirectory>();
            return directory is null ? null! : new LibGit2HistoryReader(
                repo => ResolveClone(directory, repo),
                remote,
                maxCommits,
                CloneLocks.AcquireAsync);
        });
    }

    // The directories are in-memory (configuration or the workspace list), so this blocks only briefly; the reader's contract is synchronous.
    private static string ResolveClone(IGitRepositoryDirectory directory, RepoRef repo)
    {
        var all = directory.ListAsync(CancellationToken.None).GetAwaiter().GetResult();
        var match = all.FirstOrDefault(r =>
            string.Equals(r.Repo.Provider, repo.Provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Repo.FullName, repo.FullName, StringComparison.OrdinalIgnoreCase));
        return match?.LocalClonePath ?? throw new KeyNotFoundException($"Repository {repo.Provider}/{repo.FullName} is not registered.");
    }

    private static class CloneLocks
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

        public static async Task<IDisposable> AcquireAsync(string path, CancellationToken ct)
        {
            var gate = _locks.GetOrAdd(Path.GetFullPath(path), static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct).ConfigureAwait(false);
            return new Releaser(gate);
        }

        private sealed class Releaser(SemaphoreSlim gate) : IDisposable
        {
            public void Dispose() => gate.Release();
        }
    }
}
