namespace Bazaar.Server.Git;

/// <summary>
/// The credential source a forge provider uses when the host binds none (doc 52, the token seam). Every lease is refused with
/// <see cref="GitCredentialUnavailableException"/>, so no request reaches a forge without a credential. It never invents one.
/// </summary>
public sealed class UnboundGitCredentialSource : IGitCredentialSource
{
    /// <summary>The one shared instance. It holds no state.</summary>
    public static UnboundGitCredentialSource Instance { get; } = new();

    /// <inheritdoc />
    public Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repo);
        return Task.FromException<GitCredential>(new GitCredentialUnavailableException(repo, operation));
    }
}
