using Bazaar.Server.Git;
using LibGit2Sharp;
using MergeResult = Bazaar.Server.Git.MergeResult;

namespace Bazaar.Server.Vault.Git;

/// <summary>
/// The default <see cref="IGitProvider"/> (doc 18, C12; spike S23). Uses LibGit2Sharp with its bundled native libgit2,
/// so no git executable is needed on the host. Each call opens its own <see cref="Repository"/> and disposes it; the
/// engine's repository objects are not shared between threads.
/// </summary>
/// <remarks>
/// Writes take <see cref="CheckoutLocks"/> for the checkout they change (see the single-writer rule on
/// <see cref="IGitProvider"/>). Sparse worktrees are not implemented.
/// </remarks>
public sealed class LibGit2GitProvider : IGitProvider, IGitBranchWriter
{
    private static readonly string[] _mergeStateNames = ["MERGE_HEAD", "MERGE_MSG", "MERGE_MODE", "MERGE_RR"];
    private const string _repoMarkerFile = "bazaar-repo";

    private readonly IGitRepositoryDirectory? _directory;
    private readonly IGitRemoteTransport? _remote;

    /// <summary>
    /// The host composes the provider with the repo directory (which repo a clone is) and the remote transport (for fetch and
    /// push). Both are optional so that engine-only callers keep working: without a directory no worktree gets the repo marker,
    /// and without a transport fetch and push fail with a clear error instead of guessing.
    /// </summary>
    public LibGit2GitProvider(IGitRepositoryDirectory? directory = null, IGitRemoteTransport? remote = null)
    {
        _directory = directory;
        _remote = remote;
    }

    public async Task<string> AddWorktreeAsync(string repoPath, string branch, string worktreePath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(worktreePath);
        var fullWorktreePath = Path.GetFullPath(worktreePath);

        using var _ = await CheckoutLocks.AcquireAsync(repoPath, ct).ConfigureAwait(false);
        await Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            var name = Path.GetFileName(fullWorktreePath);
            // Idempotent for a worktree that is already registered at this path (after a host restart): libgit2 would otherwise fail with
            // "a reference with that name already exists" (soak v3). A different path with the same name still fails, as before.
            if (repo.Worktrees[name] is { } existing && Directory.Exists(fullWorktreePath)
                && string.Equals(Path.GetFullPath(existing.WorktreeRepository.Info.WorkingDirectory).TrimEnd('/', '\\'), fullWorktreePath.TrimEnd('/', '\\'), StringComparison.Ordinal))
            {
                return;
            }

            var reference = repo.Branches[branch] ?? repo.CreateBranch(branch);
            repo.Worktrees.Add(reference.CanonicalName, name, fullWorktreePath, false);
        }, ct).ConfigureAwait(false);
        // The marker is written after the worktree exists, so a failed add never leaves one behind.
        var identity = await FindRepoRefAsync(repoPath, ct).ConfigureAwait(false);
        if (identity is not null)
        {
            WriteRepoMarker(fullWorktreePath, identity);
        }

        return fullWorktreePath;
    }

    public Task FetchAsync(string repoPath, CancellationToken ct) =>
        RemoteOrThrow().FetchAsync(repoPath, ct);

    public Task PushAsync(string checkoutPath, string branch, CancellationToken ct) =>
        RemoteOrThrow().PushAsync(checkoutPath, branch, ct);

    private IGitRemoteTransport RemoteOrThrow() =>
        _remote ?? throw new InvalidOperationException("No git remote transport is registered, so fetch and push are unavailable.");

    /// <summary>The repo the host registered for this clone, or null when none matches. Nothing is guessed from the remote URL.</summary>
    private async Task<RepoRef?> FindRepoRefAsync(string repoPath, CancellationToken ct)
    {
        if (_directory is null)
        {
            return null;
        }

        var clone = CheckoutLocks.Normalize(Path.GetFullPath(repoPath));
        foreach (var info in await _directory.ListAsync(ct).ConfigureAwait(false))
        {
            if (string.Equals(CheckoutLocks.Normalize(Path.GetFullPath(info.LocalClonePath)), clone, StringComparison.Ordinal))
            {
                return info.Repo;
            }
        }

        return null;
    }

    private static void WriteRepoMarker(string worktreePath, RepoRef repo)
    {
        using var worktree = OpenRepository(worktreePath);
        File.WriteAllLines(Path.Combine(worktree.Info.Path, _repoMarkerFile), [repo.Provider, repo.FullName]);
    }

    public async Task<bool> DeleteMergedBranchAsync(string repoPath, string branch, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        using var _ = await CheckoutLocks.AcquireAsync(repoPath, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            var target = repo.Branches[branch];
            if (target is null || target.IsRemote || target.IsCurrentRepositoryHead || repo.Head.Tip is null)
            {
                return false;
            }

            var mergeBase = repo.ObjectDatabase.FindMergeBase(target.Tip, repo.Head.Tip);
            if (mergeBase is null || mergeBase.Sha != target.Tip.Sha)
            {
                return false;
            }

            try
            {
                repo.Branches.Remove(target);
            }
            catch (LibGit2SharpException)
            {
                // Still checked out in a worktree: leave it for the next prune.
                return false;
            }

            return true;
        }, ct).ConfigureAwait(false);
    }

    public async Task<bool> CreateBranchAsync(string repoPath, string branch, string commitSha, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);

        using var _ = await CheckoutLocks.AcquireAsync(repoPath, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            if (repo.Branches[branch] is not null)
            {
                return false;
            }

            var commit = repo.Lookup<Commit>(commitSha) ?? throw new InvalidOperationException($"Commit {commitSha} does not exist.");
            repo.CreateBranch(branch, commit);
            return true;
        }, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<WorktreeInfo>> ListWorktreesAsync(string repoPath, CancellationToken ct) =>
        Task.Run(() => (IReadOnlyList<WorktreeInfo>)ReadWorktrees(repoPath), ct);

    public async Task<IReadOnlyList<string>> PruneWorktreesAsync(string repoPath, CancellationToken ct)
    {
        using var _ = await CheckoutLocks.AcquireAsync(repoPath, ct).ConfigureAwait(false);
        return await Task.Run(() => PruneStale(repoPath), ct).ConfigureAwait(false);
    }

    public async Task<string> CommitAsync(string checkoutPath, string message, GitIdentity author, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentNullException.ThrowIfNull(author);

        using var _ = await CheckoutLocks.AcquireAsync(checkoutPath, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var repo = OpenRepository(checkoutPath);
            Commands.Stage(repo, "*");
            var signature = Signature(author);
            return repo.Commit(message, signature, signature).Sha;
        }, ct).ConfigureAwait(false);
    }

    public async Task<MergeResult> MergeAsync(
        string checkoutPath,
        string branch,
        GitIdentity author,
        CancellationToken ct,
        string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        ArgumentNullException.ThrowIfNull(author);

        using var _ = await CheckoutLocks.AcquireAsync(checkoutPath, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var repo = OpenRepository(checkoutPath);
            var source = repo.Branches[branch] ?? throw new ArgumentException($"Branch '{branch}' does not exist.", nameof(branch));
            var options = new MergeOptions
            {
                FastForwardStrategy = FastForwardStrategy.NoFastForward,
                // With a custom message the merge commit is written below, so it can carry trailers.
                CommitOnSuccess = message is null,
            };
            var signature = Signature(author);
            var merge = repo.Merge(source, signature, options);
            return merge.Status switch
            {
                MergeStatus.UpToDate => new MergeResult(GitMergeOutcome.UpToDate, repo.Head.Tip.Sha, []),
                MergeStatus.Conflicts => new MergeResult(GitMergeOutcome.Conflicted, null, ConflictPaths(repo)),
                _ when message is null => new MergeResult(GitMergeOutcome.Merged, merge.Commit.Sha, []),
                _ => new MergeResult(GitMergeOutcome.Merged, repo.Commit(message, signature, signature).Sha, []),
            };
        }, ct).ConfigureAwait(false);
    }

    public Task EnsureRepositoryAsync(string repoPath, CancellationToken ct) =>
        Task.Run(() =>
        {
            if (!Repository.IsValid(repoPath))
            {
                Repository.Init(repoPath);
            }
        }, ct);

    public async Task<string> HeadAsync(string checkoutPath, CancellationToken ct)
    {
        using var _ = await CheckoutLocks.AcquireAsync(checkoutPath, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var repo = OpenRepository(checkoutPath);
            return repo.Head.Tip.Sha;
        }, ct).ConfigureAwait(false);
    }

    public async Task AbortMergeAsync(string checkoutPath, CancellationToken ct)
    {
        using var _ = await CheckoutLocks.AcquireAsync(checkoutPath, ct).ConfigureAwait(false);
        await Task.Run(() =>
        {
            using var repo = OpenRepository(checkoutPath);
            AbortPendingMerge(repo);
        }, ct).ConfigureAwait(false);
    }

    public async Task UnstageAsync(string checkoutPath, IReadOnlyCollection<string> paths, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return;
        }

        using var _ = await CheckoutLocks.AcquireAsync(checkoutPath, ct).ConfigureAwait(false);
        await Task.Run(() =>
        {
            using var repo = OpenRepository(checkoutPath);
            Commands.Unstage(repo, paths);
        }, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<WorkingTreeChange>> DiffWorkingTreeAsync(string checkoutPath, string baseRef, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var repo = new Repository(checkoutPath);
            var baseCommit = repo.Lookup<Commit>(baseRef)
                ?? repo.Branches[baseRef]?.Tip
                ?? throw new GitOperationException($"The base ref '{baseRef}' was not found.", null);
            var patch = repo.Diff.Compare<Patch>(baseCommit.Tree, DiffTargets.Index | DiffTargets.WorkingDirectory);
            return (IReadOnlyList<WorkingTreeChange>)patch
                .Where(p => p.Status != ChangeKind.Unmodified)
                .Select(p => new WorkingTreeChange(
                    p.Path.Replace('\\', '/'),
                    p.Status is ChangeKind.Renamed or ChangeKind.Copied ? p.OldPath.Replace('\\', '/') : null,
                    MapWorkingTreeKind(p.Status),
                    p.Patch))
                .OrderBy(f => f.Path, StringComparer.Ordinal)
                .ToList();
        }, ct);

    public Task<IReadOnlyList<WorkingTreeChange>> DiffCommitsAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var repo = new Repository(repoPath);
            var oldCommit = repo.Lookup<Commit>(oldSha) ?? throw new GitOperationException($"The commit '{oldSha}' was not found.", null);
            var newCommit = repo.Lookup<Commit>(newSha) ?? throw new GitOperationException($"The commit '{newSha}' was not found.", null);
            var patch = repo.Diff.Compare<Patch>(oldCommit.Tree, newCommit.Tree);
            return (IReadOnlyList<WorkingTreeChange>)patch
                .Where(p => p.Status != ChangeKind.Unmodified)
                .Select(p => new WorkingTreeChange(
                    p.Path.Replace('\\', '/'),
                    p.Status is ChangeKind.Renamed or ChangeKind.Copied ? p.OldPath.Replace('\\', '/') : null,
                    MapWorkingTreeKind(p.Status),
                    p.Patch))
                .OrderBy(f => f.Path, StringComparer.Ordinal)
                .ToList();
        }, ct);

    public Task<string?> GetRemoteUrlAsync(string checkoutPath, string remoteName, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var repo = new Repository(checkoutPath);
            return repo.Network.Remotes[remoteName]?.Url;
        }, ct);

    private static DiffChangeKind MapWorkingTreeKind(ChangeKind kind) => kind switch
    {
        ChangeKind.Added or ChangeKind.Untracked => DiffChangeKind.Added,
        ChangeKind.Deleted => DiffChangeKind.Deleted,
        ChangeKind.Renamed => DiffChangeKind.Renamed,
        ChangeKind.Copied => DiffChangeKind.Copied,
        ChangeKind.TypeChanged => DiffChangeKind.TypeChanged,
        _ => DiffChangeKind.Modified,
    };

    public Task<IReadOnlyList<DiffEntry>> DiffAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            var oldTree = repo.Lookup<Commit>(oldSha)?.Tree ?? throw new ArgumentException($"Commit '{oldSha}' not found.", nameof(oldSha));
            var newTree = repo.Lookup<Commit>(newSha)?.Tree ?? throw new ArgumentException($"Commit '{newSha}' not found.", nameof(newSha));
            var changes = repo.Diff.Compare<TreeChanges>(oldTree, newTree);
            return (IReadOnlyList<DiffEntry>)changes
                .Where(c => c.Status != ChangeKind.Unmodified)
                .Select(c => new DiffEntry(
                    c.Path,
                    c.Status is ChangeKind.Renamed or ChangeKind.Copied ? c.OldPath : null,
                    MapKind(c.Status)))
                .ToList();
        }, ct);

    public Task<string> ResolveCommitAsync(string repoPath, string commitish, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitish);
        return Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            var commit = repo.Lookup<Commit>(commitish)
                ?? repo.Branches[commitish]?.Tip
                ?? throw new ArgumentException($"Commit '{commitish}' not found.", nameof(commitish));
            return commit.Sha;
        }, ct);
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string repoPath, string commitSha, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            var tree = CommitTree(repo, commitSha);
            var paths = new List<string>();
            CollectBlobs(tree, string.Empty, paths);
            paths.Sort(StringComparer.Ordinal);
            return (IReadOnlyList<string>)paths;
        }, ct);

    public Task<string> ReadTextAsync(string repoPath, string commitSha, string path, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            var blob = CommitTree(repo, commitSha)[path]?.Target as Blob
                ?? throw new FileNotFoundException($"'{path}' is not a file at commit '{commitSha}'.", path);
            using var stream = blob.GetContentStream();
            using var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false));
            return reader.ReadToEnd();
        }, ct);

    public Task<IReadOnlyList<GitCommitInfo>> ListCommitsAsync(string repoPath, string? excludeSha, string includeSha, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var repo = OpenRepository(repoPath);
            var filter = new CommitFilter
            {
                IncludeReachableFrom = repo.Lookup<Commit>(includeSha) ?? throw new ArgumentException($"Commit '{includeSha}' not found.", nameof(includeSha)),
                ExcludeReachableFrom = excludeSha is null ? null : repo.Lookup<Commit>(excludeSha),
                SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Reverse,
            };
            var result = new List<GitCommitInfo>();
            foreach (var commit in repo.Commits.QueryBy(filter))
            {
                var parent = commit.Parents.FirstOrDefault();
                var changes = repo.Diff.Compare<TreeChanges>(parent?.Tree, commit.Tree);
                var touched = changes.Select(c => c.Path).Concat(changes.Where(c => c.OldPath is not null).Select(c => c.OldPath!))
                    .Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList();
                result.Add(new GitCommitInfo(
                    commit.Sha,
                    commit.Parents.Select(p => p.Sha).ToList(),
                    commit.Author.Name,
                    commit.Committer.When,
                    commit.Message,
                    touched));
            }

            return (IReadOnlyList<GitCommitInfo>)result;
        }, ct);

    private static Tree CommitTree(Repository repo, string commitSha) =>
        repo.Lookup<Commit>(commitSha)?.Tree ?? throw new ArgumentException($"Commit '{commitSha}' not found.", nameof(commitSha));

    private static void CollectBlobs(Tree tree, string prefix, List<string> paths)
    {
        foreach (var entry in tree)
        {
            var path = prefix + entry.Name;
            switch (entry.Target)
            {
                case Blob:
                    paths.Add(path);
                    break;
                case Tree subtree:
                    CollectBlobs(subtree, path + "/", paths);
                    break;
            }
        }
    }

    public async Task<RecoveryReport> RecoverAsync(string repoPath, CancellationToken ct)
    {
        using var _ = await CheckoutLocks.AcquireAsync(repoPath, ct).ConfigureAwait(false);
        var aborted = new List<string>();

        if (await Task.Run(() => AbortIfMerging(repoPath), ct).ConfigureAwait(false))
        {
            aborted.Add(repoPath);
        }

        var livePaths = await Task.Run(() => ReadWorktrees(repoPath).Where(info => !info.IsStale).Select(info => info.Path).ToList(), ct)
            .ConfigureAwait(false);

        foreach (var worktreePath in livePaths)
        {
            using var worktreeLease = await CheckoutLocks.AcquireAsync(worktreePath, ct).ConfigureAwait(false);
            if (await Task.Run(() => AbortIfMerging(worktreePath), ct).ConfigureAwait(false))
            {
                aborted.Add(worktreePath);
            }
        }

        var pruned = await Task.Run(() => PruneStale(repoPath), ct).ConfigureAwait(false);
        return new RecoveryReport(aborted, pruned);
    }

    private static bool AbortIfMerging(string checkoutPath)
    {
        using var repo = OpenRepository(checkoutPath);
        return AbortPendingMerge(repo);
    }

    private static Repository OpenRepository(string path) => new(Path.GetFullPath(path));

    private static Signature Signature(GitIdentity author) => new(author.Name, author.Email, DateTimeOffset.UtcNow);

    private static List<string> ConflictPaths(Repository repo) =>
        repo.Index.Conflicts
            .Select(c => (c.Ours ?? c.Theirs ?? c.Ancestor)?.Path)
            .Where(p => p is not null)
            .Select(p => p!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Clears merge state and hard-resets the checkout to HEAD. Returns false when no merge was pending. The branch
    /// that was merged is not touched, so it can be merged again later.
    /// </summary>
    private static bool AbortPendingMerge(Repository repo)
    {
        if (repo.Info.CurrentOperation != CurrentOperation.Merge)
        {
            return false;
        }

        // libgit2 keeps the pending merge in these state files inside the git directory (per worktree for worktrees).
        foreach (var name in _mergeStateNames)
        {
            var file = Path.Combine(repo.Info.Path, name);
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        repo.Reset(ResetMode.Hard, repo.Head.Tip);
        return true;
    }

    /// <summary>
    /// Removes the administrative data of stale worktrees: the <c>worktrees/&lt;name&gt;</c> folder of a worktree whose
    /// directory is gone and that is not locked. This is what <c>git worktree prune</c> does. LibGit2Sharp cannot
    /// do it through its API: it returns null for such worktrees (checked against LibGit2Sharp 0.32.0).
    /// </summary>
    private static List<string> PruneStale(string repoPath)
    {
        var pruned = new List<string>();
        foreach (var info in ReadWorktrees(repoPath))
        {
            if (!info.IsStale || info.IsLocked)
            {
                continue;
            }

            Directory.Delete(Path.Combine(AdminRoot(repoPath), info.Name), recursive: true);
            pruned.Add(info.Name);
        }

        return pruned;
    }

    /// <summary>
    /// Reads every worktree from its administrative folder under the repository's git directory. This is read
    /// directly rather than through LibGit2Sharp, which returns null for worktrees whose directory is gone.
    /// </summary>
    private static List<WorktreeInfo> ReadWorktrees(string repoPath)
    {
        var root = AdminRoot(repoPath);
        if (!Directory.Exists(root))
        {
            return [];
        }

        return Directory.GetDirectories(root)
            .Order(StringComparer.Ordinal)
            .Select(Describe)
            .ToList();
    }

    private static string AdminRoot(string repoPath)
    {
        using var repo = OpenRepository(repoPath);
        return Path.Combine(repo.Info.Path, "worktrees");
    }

    private static WorktreeInfo Describe(string adminDir)
    {
        var gitFilePointer = Path.Combine(adminDir, "gitdir");
        var path = File.Exists(gitFilePointer)
            ? Path.GetDirectoryName(File.ReadAllText(gitFilePointer).Trim()) ?? string.Empty
            : string.Empty;
        var isStale = path.Length == 0 || !Directory.Exists(path);

        string? branch = null;
        var headFile = Path.Combine(adminDir, "HEAD");
        if (File.Exists(headFile))
        {
            const string prefix = "ref: refs/heads/";
            var head = File.ReadAllText(headFile).Trim();
            branch = head.StartsWith(prefix, StringComparison.Ordinal) ? head[prefix.Length..] : null;
        }

        var isLocked = File.Exists(Path.Combine(adminDir, "locked"));
        return new WorktreeInfo(Path.GetFileName(adminDir), path, branch, isLocked, isStale);
    }

    private static DiffChangeKind MapKind(ChangeKind kind) => kind switch
    {
        ChangeKind.Added => DiffChangeKind.Added,
        ChangeKind.Deleted => DiffChangeKind.Deleted,
        ChangeKind.Modified => DiffChangeKind.Modified,
        ChangeKind.Renamed => DiffChangeKind.Renamed,
        ChangeKind.Copied => DiffChangeKind.Copied,
        ChangeKind.TypeChanged => DiffChangeKind.TypeChanged,
        _ => throw new InvalidOperationException($"Unexpected diff change kind '{kind}'."),
    };
}
