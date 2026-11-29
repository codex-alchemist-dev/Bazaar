using Bazaar.Server.Vault.Git;
using LibGit2Sharp;

namespace Bazaar.Server.Git.LibGit2;

/// <summary>
/// The LibGit2 <see cref="IGitHistoryReader"/> (doc 52). Reads the repo's main clone through LibGit2Sharp under the same
/// per-checkout lock the writers use, and keeps the hold short by capping the walk. The provider takes its checkout root,
/// remote name, walk cap and lock as delegates, so it does not depend on the Git module's options or lock types. The host
/// supplies them.
/// </summary>
public sealed class LibGit2HistoryReader : IGitHistoryReader
{
    private const int _maxSubjectLength = 200;

    private readonly Func<RepoRef, string> _repoRoot;
    private readonly string _remoteName;
    private readonly int _maxHistoryCommits;
    private readonly Func<string, CancellationToken, Task<IDisposable>> _acquireLock;

    /// <param name="repoRoot">The main checkout of a repository.</param>
    /// <param name="remoteName">The remote whose tracking branches are listed.</param>
    /// <param name="maxHistoryCommits">The cap on one walk.</param>
    /// <param name="acquireLock">Takes the per-checkout lock for a checkout path; the host maps the path to the writers' lock key.</param>
    public LibGit2HistoryReader(
        Func<RepoRef, string> repoRoot,
        string remoteName,
        int maxHistoryCommits,
        Func<string, CancellationToken, Task<IDisposable>> acquireLock)
    {
        _repoRoot = repoRoot ?? throw new ArgumentNullException(nameof(repoRoot));
        _remoteName = remoteName ?? throw new ArgumentNullException(nameof(remoteName));
        _maxHistoryCommits = maxHistoryCommits;
        _acquireLock = acquireLock ?? throw new ArgumentNullException(nameof(acquireLock));
    }

    public async Task<IReadOnlyList<GitRefInfo>> ListRefsAsync(RepoRef repo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var root = _repoRoot(repo);
        var remotePrefix = $"refs/remotes/{_remoteName}/";

        using var _ = await _acquireLock(root, cancellationToken).ConfigureAwait(false);
        return await Task.Run(
            () =>
            {
                using var git = new Repository(root);
                var local = new Dictionary<string, string>(StringComparer.Ordinal);
                var remote = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var branch in git.Branches)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (branch.Tip is null)
                    {
                        continue;
                    }

                    if (!branch.IsRemote)
                    {
                        local[branch.CanonicalName["refs/heads/".Length..]] = branch.Tip.Sha;
                    }
                    else if (branch.CanonicalName.StartsWith(remotePrefix, StringComparison.Ordinal))
                    {
                        var name = branch.CanonicalName[remotePrefix.Length..];
                        if (name != "HEAD")
                        {
                            remote[name] = branch.Tip.Sha;
                        }
                    }
                }

                // A local branch wins over a remote-tracking branch of the same name.
                var refs = local.Select(b => new GitRefInfo("branch", b.Key, b.Value)).ToList();
                refs.AddRange(remote.Where(b => !local.ContainsKey(b.Key)).Select(b => new GitRefInfo("branch", b.Key, b.Value)));
                foreach (var tag in git.Tags)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Annotated tags peel to their commit; a tag on a tree or blob is not a history tip.
                    if (tag.PeeledTarget is Commit commit)
                    {
                        refs.Add(new GitRefInfo("tag", tag.FriendlyName, commit.Sha));
                    }
                }

                refs.Sort(static (a, b) =>
                {
                    var byName = string.CompareOrdinal(a.Name, b.Name);
                    return byName != 0 ? byName : string.CompareOrdinal(a.Kind, b.Kind);
                });
                return (IReadOnlyList<GitRefInfo>)refs;
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GitHistoryCommit>> ReadHistoryAsync(RepoRef repo, string tipSha, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (string.IsNullOrEmpty(tipSha) || tipSha.Length is < 7 or > 40 || !tipSha.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("The tip must be a 7 to 40 character hex sha.", nameof(tipSha));
        }

        var take = Math.Clamp(limit, 1, Math.Max(1, _maxHistoryCommits));
        var root = _repoRoot(repo);

        using var _ = await _acquireLock(root, cancellationToken).ConfigureAwait(false);
        return await Task.Run(
            () =>
            {
                using var git = new Repository(root);
                Commit tip;
                try
                {
                    tip = git.Lookup<Commit>(tipSha) ?? throw new GitOperationException($"Commit '{tipSha}' not found.", null);
                }
                catch (AmbiguousSpecificationException)
                {
                    throw new GitOperationException($"Commit '{tipSha}' is ambiguous.", null);
                }

                var filter = new CommitFilter
                {
                    IncludeReachableFrom = tip,
                    SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time,
                };
                var result = new List<GitHistoryCommit>(Math.Min(take, 256));
                foreach (var commit in git.Commits.QueryBy(filter))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Add(new GitHistoryCommit(
                        commit.Sha,
                        commit.Parents.Select(p => p.Sha).ToList(),
                        commit.Author.Name,
                        commit.Author.When,
                        commit.Committer.When,
                        Subject(commit.Message)));
                    if (result.Count >= take)
                    {
                        break;
                    }
                }

                return (IReadOnlyList<GitHistoryCommit>)result;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static string Subject(string message)
    {
        var newline = message.IndexOfAny(['\r', '\n']);
        var line = (newline < 0 ? message : message[..newline]).Trim();
        return line.Length <= _maxSubjectLength ? line : line[.._maxSubjectLength];
    }
}
