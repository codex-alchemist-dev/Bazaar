namespace Bazaar.Server.Git;

/// <summary>What changed on a forge, in terms every provider can say (doc 52, doc 25 Digital Twin sources).</summary>
public enum ForgeChangeKind
{
    /// <summary>A pull or merge request was merged.</summary>
    PullRequestMerged,

    /// <summary>A CI run or check suite finished.</summary>
    CiCompleted,

    /// <summary>A tag or release was created.</summary>
    TagCreated,
}

/// <summary>One change a forge reported about a repository.</summary>
/// <param name="Provider">The provider id, for example <c>github</c>.</param>
/// <param name="RepoFullName">The repository's <c>owner/name</c> (GitLab: the full project path).</param>
/// <param name="Kind">What changed.</param>
/// <param name="At">When the forge says it happened, UTC.</param>
public sealed record ForgeChange(string Provider, string RepoFullName, ForgeChangeKind Kind, DateTimeOffset At);

/// <summary>
/// Told after a forge provider module has stored an inbound event (merge, CI result, tag). A follower module, such as the Twin's Git
/// adapter, registers one to learn about repository changes without knowing which provider reported them. Best effort: the call runs
/// after the event is stored, a failure is logged and never fails the delivery, and every registered observer is called.
/// </summary>
public interface IForgeChangeObserver
{
    /// <summary>A repository changed.</summary>
    Task OnForgeChangeAsync(ForgeChange change, CancellationToken ct);
}
