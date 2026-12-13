namespace Bazaar.Server.Git;

/// <summary>
/// Routes a credential lease to the source that owns the repository's forge (doc 52, the token seam; doc 21, "GitLab credentials" [PROPOSED]).
/// A provider with its own source (for example <c>gitlab</c>) is served by it and by nothing else, so one forge's token never reaches
/// another forge's host. Every other provider goes to the fallback, which is the source the host already bound (GitHub). Providers are matched
/// ignoring case. The router holds and logs no secret.
/// </summary>
public sealed class ForgeRoutingGitCredentialSource : IGitCredentialSource
{
    private readonly IGitCredentialSource _fallback;
    private readonly Dictionary<string, IGitCredentialSource> _byProvider;

    /// <summary>Creates the router.</summary>
    /// <param name="fallback">The source for every provider with no entry of its own.</param>
    /// <param name="byProvider">Provider id to the source that serves it.</param>
    public ForgeRoutingGitCredentialSource(IGitCredentialSource fallback, IReadOnlyDictionary<string, IGitCredentialSource> byProvider)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(byProvider);
        _fallback = fallback;
        _byProvider = new Dictionary<string, IGitCredentialSource>(byProvider, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The source a lease for <paramref name="provider"/> goes to.</summary>
    public IGitCredentialSource For(string provider) =>
        _byProvider.TryGetValue(provider ?? string.Empty, out var source) ? source : _fallback;

    /// <inheritdoc />
    public Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repo);
        return For(repo.Provider).LeaseAsync(repo, operation, cancellationToken);
    }
}
