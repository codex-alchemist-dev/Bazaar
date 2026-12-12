namespace Bazaar.Server.Git;

/// <summary>
/// The git engine behind the Vault (doc 18, decision C12). The Vault's source of truth is a git repository of Markdown
/// files; this interface hides the engine so a CLI implementation can be added later without changing callers.
/// </summary>
/// <remarks>
/// <para>
/// <b>Single-writer rule.</b> A checkout (the main checkout or a worktree) has exactly one writer at a time. Engines
/// do not make concurrent writers safe: S23 measured lost commits, dirty checkouts and damaged merge state when writers
/// shared one checkout without serialisation, while the object database stayed intact. Every write method here takes
/// the lock for the checkout it writes to, so writers inside one process are serialised per checkout.
/// </para>
/// <para>
/// <b>Merge lane.</b> All merges into the main checkout (and the abort, add, prune and recovery calls that change its
/// state) share the lock of that checkout, so they run one at a time. Commits in a worktree take that worktree's lock and
/// may run in parallel with merges into other checkouts. Callers that write from several processes must add a
/// host-level lock on top; these locks are in-process only.
/// </para>
/// <para>
/// <b>Startup.</b> Call <see cref="RecoverAsync"/> for each Vault repository before accepting writes. It aborts merges
/// left unfinished by a crash and prunes worktrees whose directories no longer exist. Branches are never deleted.
/// </para>
/// <para>
/// <b>Not supported:</b> sparse worktrees. LibGit2Sharp has no sparse-checkout API (S23, A4), so
/// <see cref="AddWorktreeAsync"/> always materialises the whole tree. Privacy for per-agent areas stays with the Vault
/// read layer until doc 18 decides the sparse-worktree path.
/// </para>
/// </remarks>
public interface IGitProvider
{
    /// <summary>
    /// Creates a worktree at <paramref name="worktreePath"/> checked out to <paramref name="branch"/>. The branch is
    /// created from HEAD when it does not exist. Returns the full path of the new worktree.
    /// </summary>
    Task<string> AddWorktreeAsync(string repoPath, string branch, string worktreePath, CancellationToken ct);

    /// <summary>Lists the worktrees of a repository, including stale ones whose directories are gone.</summary>
    Task<IReadOnlyList<WorktreeInfo>> ListWorktreesAsync(string repoPath, CancellationToken ct);

    /// <summary>
    /// Removes the administrative data of stale worktrees (directory missing, not locked). Returns the names pruned.
    /// Worktree directories that still exist are never touched.
    /// </summary>
    /// <summary>
    /// Deletes a local branch that is fully merged into HEAD, so no commit is lost, and returns whether it was deleted. A branch that
    /// is missing, checked out in a worktree, or not merged is left alone and returns false. The default does nothing, so a fake
    /// that does not model branches keeps working.
    /// </summary>
    Task<bool> DeleteMergedBranchAsync(string repoPath, string branch, CancellationToken ct) => Task.FromResult(false);

    Task<IReadOnlyList<string>> PruneWorktreesAsync(string repoPath, CancellationToken ct);

    /// <summary>
    /// Stages every change in the checkout (additions, edits and deletions, ignored files excluded) and commits it on the
    /// checked-out branch. Returns the new commit SHA. Fails with an engine exception when nothing has changed.
    /// </summary>
    Task<string> CommitAsync(string checkoutPath, string message, GitIdentity author, CancellationToken ct);

    /// <summary>
    /// Merges <paramref name="branch"/> into the checkout's current branch, always recording a merge commit when the
    /// merge is clean (no fast-forward). On conflicts nothing is committed: the conflicting paths are reported, the
    /// working tree keeps conflict markers, and the merge stays pending until <see cref="AbortMergeAsync"/> is called.
    /// </summary>
    /// <param name="message">
    /// The merge commit message. Null keeps the engine's default ("Merge branch ..."). Writers pass trailers here.
    /// </param>
    Task<MergeResult> MergeAsync(string checkoutPath, string branch, GitIdentity author, CancellationToken ct, string? message = null);

    /// <summary>Returns the commit SHA that HEAD of the checkout points to.</summary>
    Task<string> HeadAsync(string checkoutPath, CancellationToken ct);

    /// <summary>
    /// Makes <paramref name="repoPath"/> a git repository when it is not one yet (creates the directory's repository). An existing
    /// repository is left alone. Engines that cannot create repositories throw <see cref="NotSupportedException"/>.
    /// </summary>
    Task EnsureRepositoryAsync(string repoPath, CancellationToken ct) =>
        throw new NotSupportedException($"{GetType().Name} does not create repositories.");

    /// <summary>
    /// Abandons a pending merge: restores the checkout to its HEAD (index and working tree) and removes the merge state.
    /// The merged branch is kept. Does nothing when no merge is pending.
    /// </summary>
    Task AbortMergeAsync(string checkoutPath, CancellationToken ct);

    /// <summary>
    /// Resets the index entries of <paramref name="paths"/> (repository-relative, '/' separated) to HEAD, leaving the working
    /// tree alone. A writer calls it after it restored the files of a failed write, so nothing of that write stays staged.
    /// An engine that cannot unstage throws <see cref="NotSupportedException"/> (the default), so the rollback fails and the
    /// writer refuses the write instead of leaving staged files for the next commit to sweep in.
    /// </summary>
    Task UnstageAsync(string checkoutPath, IReadOnlyCollection<string> paths, CancellationToken ct) =>
        throw new NotSupportedException($"{GetType().Name} does not unstage paths.");

    /// <summary>Lists the files that differ between two commits.</summary>
    Task<IReadOnlyList<DiffEntry>> DiffAsync(string repoPath, string oldSha, string newSha, CancellationToken ct);

    /// <summary>
    /// Lists the files that differ between <paramref name="baseRef"/> (a branch, tag or commit) and the checkout's index and
    /// working tree, with a unified patch per file. Untracked files count as added. Ordinal-sorted by path. Throws
    /// <see cref="GitOperationException"/> when the base ref does not exist. Engines without a working tree throw <see cref="NotSupportedException"/>.
    /// </summary>
    Task<IReadOnlyList<WorkingTreeChange>> DiffWorkingTreeAsync(string checkoutPath, string baseRef, CancellationToken ct) =>
        throw new NotSupportedException($"{GetType().Name} does not diff working trees.");

    /// <summary>
    /// Lists the files that differ between two commits of a repository (a PR's base and head), with a unified patch per file, ordinal-sorted by
    /// path. Throws <see cref="GitOperationException"/> when either commit does not exist. Engines that cannot diff commits throw <see cref="NotSupportedException"/>.
    /// </summary>
    Task<IReadOnlyList<WorkingTreeChange>> DiffCommitsAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) =>
        throw new NotSupportedException($"{GetType().Name} does not diff commits.");

    /// <summary>Returns the URL of a named remote of the checkout, or null when the remote is not configured.</summary>
    Task<string?> GetRemoteUrlAsync(string checkoutPath, string remoteName, CancellationToken ct) =>
        throw new NotSupportedException($"{GetType().Name} does not read remotes.");

    /// <summary>Resolves a commit-ish (branch, tag or SHA) in a repository to its full SHA. Throws when it does not exist.</summary>
    Task<string> ResolveCommitAsync(string repoPath, string commitish, CancellationToken ct);

    /// <summary>Lists every blob path in the tree of <paramref name="commitSha"/>, ordinal-sorted, '/' separated.</summary>
    Task<IReadOnlyList<string>> ListFilesAsync(string repoPath, string commitSha, CancellationToken ct);

    /// <summary>Reads a UTF-8 text file from the tree of <paramref name="commitSha"/>, byte-for-byte (line endings kept).</summary>
    Task<string> ReadTextAsync(string repoPath, string commitSha, string path, CancellationToken ct);

    /// <summary>
    /// Lists the commits reachable from <paramref name="includeSha"/> and not from <paramref name="excludeSha"/> (all of
    /// them when null), oldest first, with parents, author, committer time, message and the paths each commit touches
    /// against its first parent.
    /// </summary>
    Task<IReadOnlyList<GitCommitInfo>> ListCommitsAsync(string repoPath, string? excludeSha, string includeSha, CancellationToken ct);

    /// <summary>
    /// Startup recovery: aborts merges left pending in the main checkout and in each worktree, then prunes stale
    /// worktrees. Safe to run repeatedly.
    /// </summary>
    Task<RecoveryReport> RecoverAsync(string repoPath, CancellationToken ct);

    /// <summary>
    /// Fetches the remotes of a repository (doc 52, ported from the Git engine). Engines that cannot reach a remote throw
    /// <see cref="NotSupportedException"/>; they never report success without fetching.
    /// </summary>
    Task FetchAsync(string repoPath, CancellationToken ct) =>
        throw new NotSupportedException($"{GetType().Name} does not fetch from remotes.");

    /// <summary>
    /// Pushes <paramref name="branch"/> of a checkout to its remote, with credentials leased for the call (doc 21, host-side
    /// pushes only). Engines that cannot push throw <see cref="NotSupportedException"/>; they never report success without pushing.
    /// </summary>
    Task PushAsync(string checkoutPath, string branch, CancellationToken ct) =>
        throw new NotSupportedException($"{GetType().Name} does not push to remotes.");
}

/// <summary>The author and committer identity written to commits made by the provider.</summary>
public sealed record GitIdentity(string Name, string Email);

/// <summary>A worktree of a repository. <see cref="Branch"/> is null when HEAD is detached.</summary>
public sealed record WorktreeInfo(string Name, string Path, string? Branch, bool IsLocked, bool IsStale);

public enum GitMergeOutcome
{
    /// <summary>The branch is already contained in HEAD; nothing changed.</summary>
    UpToDate,

    /// <summary>The merge completed and a commit was recorded.</summary>
    Merged,

    /// <summary>The merge stopped with conflicts. Nothing is committed and the merge is pending.</summary>
    Conflicted,
}

/// <param name="Outcome">What the merge did.</param>
/// <param name="CommitSha">The commit at HEAD after the merge; null when conflicted.</param>
/// <param name="ConflictPaths">Repository-relative paths with conflicts, ordinal-sorted; empty unless conflicted.</param>
public sealed record MergeResult(GitMergeOutcome Outcome, string? CommitSha, IReadOnlyList<string> ConflictPaths);

public enum DiffChangeKind
{
    Added,
    Deleted,
    Modified,
    Renamed,
    Copied,
    TypeChanged,
}

/// <param name="Path">The path in the new commit (or the old one for deletions).</param>
/// <param name="OldPath">The previous path for renames and copies; otherwise null.</param>
public sealed record DiffEntry(string Path, string? OldPath, DiffChangeKind Kind);

/// <summary>One file that differs between a base ref and a checkout's working tree.</summary>
/// <param name="Path">The repository-relative path, '/' separated.</param>
/// <param name="OldPath">The previous path for renames and copies; otherwise null.</param>
/// <param name="Kind">What changed.</param>
/// <param name="Patch">The unified patch for the file.</param>
public sealed record WorkingTreeChange(string Path, string? OldPath, DiffChangeKind Kind, string Patch);

/// <param name="AbortedMerges">Checkout paths whose unfinished merges were aborted.</param>
/// <param name="PrunedWorktrees">Names of stale worktrees removed.</param>
public sealed record RecoveryReport(IReadOnlyList<string> AbortedMerges, IReadOnlyList<string> PrunedWorktrees);

/// <summary>One commit as the Vault index reads it. <see cref="TouchedPaths"/> is ordinal-sorted.</summary>
public sealed record GitCommitInfo(
    string Sha,
    IReadOnlyList<string> Parents,
    string AuthorName,
    DateTimeOffset CommittedAt,
    string Message,
    IReadOnlyList<string> TouchedPaths);
