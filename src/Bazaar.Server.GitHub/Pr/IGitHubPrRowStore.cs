namespace Bazaar.Server.GitHub.Pr;

/// <summary>One <c>github_pr</c> row as <see cref="GitHubPrService"/> writes it. The provider stores it as given.</summary>
public sealed record GitHubPrRow(
    string PrNodeId,
    string RepoNodeId,
    int Number,
    Guid GcId,
    string? HeadSha,
    string? HeadRef,
    string? BaseRef,
    string? State,
    bool? Draft,
    DateTimeOffset UpdatedAt,
    string? Title,
    string? AuthorLogin,
    string? RepoFullName,
    DateTimeOffset? MergedAt = null);

/// <summary>The stored PR row as an event sees it, read under the row lock.</summary>
/// <param name="GcId">The PR's GC.</param>
/// <param name="UpdatedAt">The stored <c>updated_at</c>; the unix epoch on a row first made by a comment-type event.</param>
/// <param name="HeadSha">The stored head SHA, trimmed, or null.</param>
/// <param name="MergedAt">The stored <c>merged_at</c>, or null while the PR has not merged.</param>
public sealed record GitHubPrRowState(Guid GcId, DateTimeOffset UpdatedAt, string? HeadSha, DateTimeOffset? MergedAt = null);

/// <summary>What one <see cref="IGitHubPrRowStore.UpsertAsync"/> call did.</summary>
/// <param name="GcId">The PR's GC, from the stored row.</param>
/// <param name="Inserted">True when this call inserted the row.</param>
/// <param name="Updated">True when the update delegate returned a row and it was written.</param>
public sealed record GitHubPrRowResult(Guid GcId, bool Inserted, bool Updated);

/// <summary>The durable side of the PR read model (doc 21, <c>github_pr</c>). The Postgres provider implements it.</summary>
public interface IGitHubPrRowStore
{
    /// <summary>The GC of a registered PR, or null when the PR is not known.</summary>
    Task<Guid?> FindGcIdAsync(string prNodeId, CancellationToken cancellationToken);

    /// <summary>
    /// One transaction over the PR row. When <paramref name="insert"/> is not null the row is inserted (on conflict do nothing) and
    /// reported as <see cref="GitHubPrRowResult.Inserted"/>. Otherwise the stored row is locked and
    /// <paramref name="update"/> decides, from that row, whether a new row is written over it. Returns null when no row exists.
    /// </summary>
    Task<GitHubPrRowResult?> UpsertAsync(string prNodeId, GitHubPrRow? insert, Func<GitHubPrRowState, GitHubPrRow?> update, CancellationToken cancellationToken);
}
