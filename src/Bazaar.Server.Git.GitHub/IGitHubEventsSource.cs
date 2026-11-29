namespace Bazaar.Server.Git.GitHub;

/// <summary>
/// The GitHub-only reads that <see cref="IForgeProvider"/> has no neutral shape for: the repository Events API (doc 21, Ingress) and
/// the repository node id. They live here, not on the neutral contract, so GitHub concepts (ETag polling, GraphQL node ids) stay in
/// the GitHub provider (doc 52, Forges). Implemented by <see cref="GitHubEventsSource"/>. Credentials are leased through
/// <see cref="IGitCredentialSource"/>, so a repository is mapped to its installation by the host's credential source.
/// </summary>
public interface IGitHubEventsSource
{
    /// <summary>
    /// One conditional read of the repository Events API. The caller owns the ETag so it can tell "not modified" from new events.
    /// Rate-limit waits and retries follow the provider's policy; a limit that cannot be waited out surfaces as
    /// <see cref="GitHubApiException"/> with <see cref="GitHubApiException.RetryAfter"/> set.
    /// </summary>
    Task<RepositoryEventsPage> ListRepositoryEventsAsync(RepositoryEventsRequest request, CancellationToken cancellationToken);

    /// <summary>The repository's GraphQL node id. Repos are keyed by node id so renames do not break mappings (doc 21, Behaviour).</summary>
    Task<string> GetRepositoryNodeIdAsync(string owner, string repo, CancellationToken cancellationToken);
}

/// <summary>Request for one page of repository events. <paramref name="ETag"/> is the value from the last 200, or null for an unconditional read.</summary>
public sealed record RepositoryEventsRequest(string Owner, string Repo, string? ETag);

/// <summary>
/// The result of one Events API read. When <see cref="NotModified"/> is true, <see cref="Body"/> is empty and the previous ETag stays current.
/// <see cref="PollInterval"/> is GitHub's <c>X-Poll-Interval</c>, which the caller must not poll faster than.
/// </summary>
public sealed record RepositoryEventsPage(bool NotModified, string? ETag, TimeSpan? PollInterval, string Body);
