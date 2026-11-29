using Bazaar.Server.GitHub.Events;

namespace Bazaar.Server.GitHub.Pr;

/// <summary>An open PR found in the <c>github_pr</c> read model.</summary>
public sealed record GitHubPrMatch(string PrNodeId, int Number, string? AuthorLogin);

/// <summary>
/// Finds the open PR that a <c>check_run</c>, <c>check_suite</c> or <c>push</c> belongs to (doc 21, Event mapping; doc 40 GitHub).
/// Those payloads carry no PR node id, so the PR is resolved from the read model, never from GitHub.
/// </summary>
public interface IGitHubPrLookup
{
    /// <summary>
    /// The open PR in <paramref name="repoNodeId"/> whose number is in <paramref name="numbers"/>, else the one whose stored head SHA
    /// is <paramref name="headSha"/>, else the one whose stored same-repository head branch is <paramref name="headRef"/> (a push to the
    /// PR branch before the stored head SHA is updated; PROPOSED). Null when none matches. With several matches the lowest PR number wins.
    /// </summary>
    Task<GitHubPrMatch?> FindOpenAsync(string repoNodeId, IReadOnlyList<int> numbers, string? headSha, string? headRef, CancellationToken cancellationToken);
}

/// <summary>Fills the PR node id of a PR-less event from an <see cref="IGitHubPrLookup"/>. Pure apart from the lookup call.</summary>
public static class GitHubPrResolver
{
    /// <summary>
    /// For <c>check_run</c>, <c>check_suite</c> and <c>push</c> without a PR node id: returns the event with <see cref="GitHubEvent.PrNodeId"/>
    /// and, when missing, <see cref="GitHubEvent.PrAuthorLogin"/> set from the matching open PR. Any other event, an event that already
    /// names a PR, or one with no match is returned unchanged, so an unknown PR produces no effect and no error.
    /// </summary>
    public static async Task<GitHubEvent> ResolveAsync(IGitHubPrLookup? lookup, GitHubEvent gitHubEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gitHubEvent);
        if (lookup is null || gitHubEvent.PrNodeId is not null || gitHubEvent.EventName is not ("check_run" or "check_suite" or "push"))
            return gitHubEvent;

        var match = await lookup.FindOpenAsync(gitHubEvent.RepoNodeId, gitHubEvent.PullRequestNumbers, gitHubEvent.HeadSha, gitHubEvent.HeadRef, cancellationToken).ConfigureAwait(false);
        return match is null
            ? gitHubEvent
            : gitHubEvent with { PrNodeId = match.PrNodeId, PrAuthorLogin = gitHubEvent.PrAuthorLogin ?? match.AuthorLogin };
    }
}

/// <summary>Used when there is no database: nothing is registered, so nothing matches.</summary>
public sealed class NoGitHubPrLookup : IGitHubPrLookup
{
    public Task<GitHubPrMatch?> FindOpenAsync(string repoNodeId, IReadOnlyList<int> numbers, string? headSha, string? headRef, CancellationToken cancellationToken) =>
        Task.FromResult<GitHubPrMatch?>(null);
}
