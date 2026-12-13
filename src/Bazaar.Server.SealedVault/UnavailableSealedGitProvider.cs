using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.SealedGit;
using Bazaar.Server.SealedVault;

namespace Bazaar.Server.SealedVault;

/// <summary>
/// The git provider and <see cref="ISealedVault"/> while the sealed git or sealed storage services are missing
/// (docs/design/BAZAAR-COMPONENTS.md section 4.3). It fails closed: every call that touches the sealed Vault (anything at or below
/// the mount root) refuses with <see cref="PartUnavailableException"/>, so the Vault is never read or written in the clear and no
/// plaintext checkout is made. Calls on any other repository pass to the engine untouched, as they do with the sealed provider.
/// </summary>
/// <param name="inner">The engine provider, used only for repositories outside the mount root.</param>
/// <param name="options">The normalised sealed Vault settings.</param>
/// <param name="part">The degraded part, named in the refusal.</param>
public sealed class UnavailableSealedGitProvider(IGitProvider inner, SealedVaultOptions options, DegradedPart part) : IGitProvider, ISealedVault
{
    private readonly IGitProvider _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly SealedVaultOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly DegradedPart _part = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public string Scope => "vault:" + _options.Name;

    /// <inheritdoc />
    public string RepoPath => _options.RepoPath;

    /// <inheritdoc />
    public bool IsMounted => false;

    /// <inheritdoc />
    public bool IsFaulted => true;

    /// <inheritdoc />
    public Task EnsureMountedAsync(CancellationToken cancellationToken = default) =>
        Task.FromException(new PartUnavailableException(_part));

    /// <inheritdoc />
    public Task<string> AddWorktreeAsync(string repoPath, string branch, string worktreePath, CancellationToken ct) =>
        IsVault(repoPath) || IsVault(worktreePath) ? Refuse<string>() : _inner.AddWorktreeAsync(repoPath, branch, worktreePath, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<WorktreeInfo>> ListWorktreesAsync(string repoPath, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<IReadOnlyList<WorktreeInfo>>() : _inner.ListWorktreesAsync(repoPath, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> PruneWorktreesAsync(string repoPath, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<IReadOnlyList<string>>() : _inner.PruneWorktreesAsync(repoPath, ct);

    /// <inheritdoc />
    public Task<string> CommitAsync(string checkoutPath, string message, GitIdentity author, CancellationToken ct) =>
        IsVault(checkoutPath) ? Refuse<string>() : _inner.CommitAsync(checkoutPath, message, author, ct);

    /// <inheritdoc />
    public Task EnsureRepositoryAsync(string repoPath, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<bool>() : _inner.EnsureRepositoryAsync(repoPath, ct);

    /// <inheritdoc />
    public Task<MergeResult> MergeAsync(string checkoutPath, string branch, GitIdentity author, CancellationToken ct, string? message = null) =>
        IsVault(checkoutPath) ? Refuse<MergeResult>() : _inner.MergeAsync(checkoutPath, branch, author, ct, message);

    /// <inheritdoc />
    public Task<string> HeadAsync(string checkoutPath, CancellationToken ct) =>
        IsVault(checkoutPath) ? Refuse<string>() : _inner.HeadAsync(checkoutPath, ct);

    /// <inheritdoc />
    public Task AbortMergeAsync(string checkoutPath, CancellationToken ct) =>
        IsVault(checkoutPath) ? Refuse<bool>() : _inner.AbortMergeAsync(checkoutPath, ct);

    /// <inheritdoc />
    public Task UnstageAsync(string checkoutPath, IReadOnlyCollection<string> paths, CancellationToken ct) =>
        IsVault(checkoutPath) ? Refuse<bool>() : _inner.UnstageAsync(checkoutPath, paths, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<DiffEntry>> DiffAsync(string repoPath, string oldSha, string newSha, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<IReadOnlyList<DiffEntry>>() : _inner.DiffAsync(repoPath, oldSha, newSha, ct);

    /// <inheritdoc />
    public Task<string> ResolveCommitAsync(string repoPath, string commitish, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<string>() : _inner.ResolveCommitAsync(repoPath, commitish, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListFilesAsync(string repoPath, string commitSha, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<IReadOnlyList<string>>() : _inner.ListFilesAsync(repoPath, commitSha, ct);

    /// <inheritdoc />
    public Task<string> ReadTextAsync(string repoPath, string commitSha, string path, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<string>() : _inner.ReadTextAsync(repoPath, commitSha, path, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<GitCommitInfo>> ListCommitsAsync(string repoPath, string? excludeSha, string includeSha, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<IReadOnlyList<GitCommitInfo>>() : _inner.ListCommitsAsync(repoPath, excludeSha, includeSha, ct);

    /// <inheritdoc />
    public Task<RecoveryReport> RecoverAsync(string repoPath, CancellationToken ct) =>
        IsVault(repoPath) ? Refuse<RecoveryReport>() : _inner.RecoverAsync(repoPath, ct);

    /// <summary>True for a path at or below the mount root. A path that cannot be resolved counts as the Vault, so the refusal wins.</summary>
    private bool IsVault(string path)
    {
        try
        {
            return SealedPaths.IsAtOrInside(SealedPaths.Canonicalize(path), _options.MountRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or NotSupportedException)
        {
            return true;
        }
    }

    private Task<T> Refuse<T>() => Task.FromException<T>(new PartUnavailableException(_part));
}
