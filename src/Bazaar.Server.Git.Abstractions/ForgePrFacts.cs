namespace Bazaar.Server.Git;

/// <summary>
/// A fact about a pull or merge request that a forge provider module has stored, in terms every provider can say (doc 21, "Merged-PR
/// and revert facts for the outcome ledger", PROPOSED).
/// </summary>
/// <param name="Provider">The provider id, for example <c>github</c>.</param>
/// <param name="RepoFullName">The repository's <c>owner/name</c> (GitLab: the full project path).</param>
/// <param name="Number">The PR number the fact is about. For <see cref="PrReverted"/> this is the reverted original.</param>
/// <param name="OccurredAt">When the forge says it happened, UTC.</param>
public abstract record ForgePrFact(string Provider, string RepoFullName, int Number, DateTimeOffset OccurredAt);

/// <summary>A PR was merged.</summary>
/// <param name="Title">The PR title at merge.</param>
/// <param name="AuthorLogin">The login of the PR author (empty when the forge did not say).</param>
/// <param name="MergedAt">When it merged, UTC.</param>
public sealed record PrMerged(string Provider, string RepoFullName, int Number, DateTimeOffset OccurredAt, string Title, string AuthorLogin, DateTimeOffset MergedAt)
    : ForgePrFact(Provider, RepoFullName, Number, OccurredAt);

/// <summary>A merged PR was reverted by another merged PR. <c>Number</c> is the reverted original.</summary>
/// <param name="RevertNumber">The PR that reverts the original.</param>
/// <param name="OriginalMergedAt">The stored merge time of the original, which bounds the revert window.</param>
public sealed record PrReverted(string Provider, string RepoFullName, int Number, DateTimeOffset OccurredAt, int RevertNumber, DateTimeOffset OriginalMergedAt)
    : ForgePrFact(Provider, RepoFullName, Number, OccurredAt);

/// <summary>
/// Told after a forge provider module has stored a PR event that gives a <see cref="ForgePrFact"/>. Best effort: the call runs after the
/// event is stored, a failure is logged and never fails the delivery, and every registered observer is called.
/// </summary>
public interface IForgePrFactObserver
{
    /// <summary>A PR fact was reported.</summary>
    Task OnPrFactAsync(ForgePrFact fact, CancellationToken ct);
}

/// <summary>A merged PR as the provider module stored it.</summary>
/// <param name="MergedAt">The stored merge time.</param>
/// <param name="AuthorLogin">The stored author login, or null when none was recorded.</param>
public sealed record ForgeMergedPr(DateTimeOffset MergedAt, string? AuthorLogin);

/// <summary>Looks up a merged PR a provider module stored. Null when the PR is unknown or has no merge time.</summary>
public interface IForgeMergedPrLookup
{
    /// <summary>The stored merge time and author of PR <paramref name="number"/>, or null.</summary>
    Task<ForgeMergedPr?> FindMergedAsync(string provider, string repoFullName, int number, CancellationToken ct);
}

/// <summary>Resolves a forge login to a registered agent through the directory the provider module uses.</summary>
public interface IForgeAgentDirectory
{
    /// <summary>The agent id for <paramref name="login"/>, or null when the login is not a registered agent.</summary>
    Task<Guid?> ResolveAgentAsync(string provider, string login, CancellationToken ct);
}
