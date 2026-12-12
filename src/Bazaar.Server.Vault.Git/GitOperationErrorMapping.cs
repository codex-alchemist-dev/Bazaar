using Bazaar.Server.Git;
using LibGit2Sharp;
using MergeResult = Bazaar.Server.Git.MergeResult;

namespace Bazaar.Server.Vault.Git;

/// <summary>
/// Maps the LibGit2Sharp engine failures of <see cref="LibGit2GitProvider"/> to the neutral <see cref="GitOperationException"/>.
/// The component registers this wrapper as <see cref="IGitProvider"/>, so no caller depends on the engine's exception type.
/// Documented argument and state errors are not wrapped.
/// </summary>
public sealed class GitOperationErrorMapping(LibGit2GitProvider inner) : IGitProvider, IGitBranchWriter
{
    public Task<string> AddWorktreeAsync(string repoPath, string branch, string worktreePath, CancellationToken ct) =>
        Map(() => inner.AddWorktreeAsync(repoPath, branch, worktreePath, ct));

    public Task<IReadOnlyList<WorktreeInfo>> ListWorktreesAsync(string repoPath, CancellationToken ct) =>
        Map(() => inner.ListWorktreesAsync(repoPath, ct));

    public Task<bool> DeleteMergedBranchAsync(string repoPath, string branch, CancellationToken ct) =>
        Map(() => inner.DeleteMergedBranchAsync(repoPath, branch, ct));

    public Task<IReadOnlyList<string>> PruneWorktreesAsync(string repoPath, CancellationToken ct) =>
        Map(() => inner.PruneWorktreesAsync(repoPath, ct));

    public Task<string> CommitAsync(string checkoutPath, string message, GitIdentity author, CancellationToken ct) =>
        Map(() => inner.CommitAsync(checkoutPath, message, author, ct));

    public Task<MergeResult> MergeAsync(string checkoutPath, string branch, GitIdentity author, CancellationToken ct, string? message = null) =>
        Map(() => inner.MergeAsync(checkoutPath, branch, author, ct, message));

    public Task<string> HeadAsync(string checkoutPath, CancellationToken ct) =>
        Map(() => inner.HeadAsync(checkoutPath, ct));

    public Task AbortMergeAsync(string checkoutPath, CancellationToken ct) =>
        MapVoid(() => inner.AbortMergeAsync(checkoutPath, ct));

    // The interface answers NotSupportedException for these unless they are forwarded, and the engine implements all four.
    public Task EnsureRepositoryAsync(string repoPath, CancellationToken ct) =>
        MapVoid(() => inner.EnsureRepositoryAsync(repoPath, ct));

    public Task UnstageAsync(string checkoutPath, IReadOnlyCollection<string> paths, CancellationToken ct) =>
        MapVoid(() => inner.UnstageAsync(checkoutPath, paths, ct));

    public Task<IReadOnlyList<WorkingTreeChange>> DiffWorkingTreeAsync(string checkoutPath, string baseRef, CancellationToken ct) =>
        Map(() => inner.DiffWorkingTreeAsync(checkoutPath, baseRef, ct));

    public Task<IReadOnlyList<WorkingTreeChange>> DiffCommitsAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) =>
        Map(() => inner.DiffCommitsAsync(repoPath, oldSha, newSha, ct));

    public Task<string?> GetRemoteUrlAsync(string checkoutPath, string remoteName, CancellationToken ct) =>
        Map(() => inner.GetRemoteUrlAsync(checkoutPath, remoteName, ct));

    public Task<IReadOnlyList<DiffEntry>> DiffAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) =>
        Map(() => inner.DiffAsync(repoPath, oldSha, newSha, ct));

    public Task<string> ResolveCommitAsync(string repoPath, string commitish, CancellationToken ct) =>
        Map(() => inner.ResolveCommitAsync(repoPath, commitish, ct));

    public Task<IReadOnlyList<string>> ListFilesAsync(string repoPath, string commitSha, CancellationToken ct) =>
        Map(() => inner.ListFilesAsync(repoPath, commitSha, ct));

    public Task<string> ReadTextAsync(string repoPath, string commitSha, string path, CancellationToken ct) =>
        Map(() => inner.ReadTextAsync(repoPath, commitSha, path, ct));

    public Task<IReadOnlyList<GitCommitInfo>> ListCommitsAsync(string repoPath, string? excludeSha, string includeSha, CancellationToken ct) =>
        Map(() => inner.ListCommitsAsync(repoPath, excludeSha, includeSha, ct));

    public Task<RecoveryReport> RecoverAsync(string repoPath, CancellationToken ct) =>
        Map(() => inner.RecoverAsync(repoPath, ct));

    public Task<bool> CreateBranchAsync(string repoPath, string branch, string commitSha, CancellationToken ct) =>
        Map(() => inner.CreateBranchAsync(repoPath, branch, commitSha, ct));

    // The engine does not implement these yet; the interface defaults answer NotSupportedException, so call them through the interface.
    public Task FetchAsync(string repoPath, CancellationToken ct) =>
        MapVoid(() => ((IGitProvider)inner).FetchAsync(repoPath, ct));

    public Task PushAsync(string checkoutPath, string branch, CancellationToken ct) =>
        MapVoid(() => ((IGitProvider)inner).PushAsync(checkoutPath, branch, ct));

    private static async Task MapVoid(Func<Task> operation)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (LibGit2SharpException e)
        {
            throw new GitOperationException("The git engine failed: " + e.Message, e);
        }
    }

    private static async Task<T> Map<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (LibGit2SharpException e)
        {
            throw new GitOperationException("The git engine failed: " + e.Message, e);
        }
    }
}
