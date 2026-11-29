namespace Bazaar.Server.GitHub.Issues;

/// <summary>One <c>github_issue</c> row as <see cref="GitHubIssueService"/> writes it. The provider stores it as given.</summary>
public sealed record GitHubIssueRow(
    string IssueNodeId,
    string RepoNodeId,
    int Number,
    Guid GcId,
    string? State,
    DateTimeOffset UpdatedAt,
    string? Title,
    string? AuthorLogin);

/// <summary>The stored issue row as an event sees it, read under the row lock.</summary>
/// <param name="GcId">The issue's GC.</param>
/// <param name="UpdatedAt">The stored <c>updated_at</c>; the unix epoch on a row first made by a comment-type event.</param>
public sealed record GitHubIssueRowState(Guid GcId, DateTimeOffset UpdatedAt);

/// <summary>What one <see cref="IGitHubIssueRowStore.UpsertAsync"/> call did.</summary>
/// <param name="GcId">The issue's GC, from the stored row.</param>
/// <param name="Inserted">True when this call inserted the row.</param>
/// <param name="Updated">True when the update delegate returned a row and it was written.</param>
public sealed record GitHubIssueRowResult(Guid GcId, bool Inserted, bool Updated);

/// <summary>The durable side of the issue read model (doc 21, <c>github_issue</c>). The Postgres provider implements it.</summary>
public interface IGitHubIssueRowStore
{
    /// <summary>The GC of a registered issue, or null when the issue is not known.</summary>
    Task<Guid?> FindGcIdAsync(string issueNodeId, CancellationToken cancellationToken);

    /// <summary>
    /// One transaction over the issue row. When <paramref name="insert"/> is not null the row is inserted (on conflict do nothing) and
    /// reported as <see cref="GitHubIssueRowResult.Inserted"/>. Otherwise the stored row is locked and
    /// <paramref name="update"/> decides, from that row, whether a new row is written over it. Returns null when no row exists.
    /// </summary>
    Task<GitHubIssueRowResult?> UpsertAsync(string issueNodeId, GitHubIssueRow? insert, Func<GitHubIssueRowState, GitHubIssueRow?> update, CancellationToken cancellationToken);
}
