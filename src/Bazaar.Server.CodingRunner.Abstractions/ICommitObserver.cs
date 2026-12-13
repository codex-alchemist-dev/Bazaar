namespace Bazaar.Server.CodingRunner;

/// <summary>
/// Told after the <c>git_commit</c> tool made a commit (doc 17, "Commit observers" [PROPOSED]). A module that wants to react to agent
/// commits, for example to link them to the board card the branch belongs to (doc 12, "Commit links"), implements this and registers it.
/// The tool never fails because an observer did: a failing observer is skipped.
/// </summary>
public interface ICommitObserver
{
    /// <summary>A commit was made on <paramref name="branch"/> in <paramref name="agentId"/>'s worktree.</summary>
    /// <param name="agentId">The committing agent.</param>
    /// <param name="branch">The worktree's branch, <c>agent/&lt;task&gt;</c> for a per-task worktree.</param>
    /// <param name="sha">The commit's full lowercase hexadecimal SHA.</param>
    /// <param name="cancellationToken">Cancels the notification.</param>
    Task OnCommitAsync(string agentId, string branch, string sha, CancellationToken cancellationToken);
}

/// <summary>
/// Told after the <c>git_push_draft_pr</c> tool pushed the branch and the forge opened the draft pull request (doc 17, "Draft pull request
/// observers" [PROPOSED]). A module that wants to react, for example to link the pull request to the board card the branch belongs to
/// (doc 12, "Pull request links"), implements this and registers it. The tool never fails because an observer did: a failing observer is skipped.
/// </summary>
public interface IDraftPrObserver
{
    /// <summary>A draft pull request was opened from <paramref name="branch"/> in <paramref name="agentId"/>'s worktree.</summary>
    /// <param name="agentId">The pushing agent.</param>
    /// <param name="branch">The worktree's branch, <c>agent/&lt;task&gt;</c> for a per-task worktree.</param>
    /// <param name="number">The pull request number.</param>
    /// <param name="url">The pull request's web address, built by the host (<c>&lt;web base&gt;/&lt;owner&gt;/&lt;repo&gt;/pull/&lt;number&gt;</c>), never by the agent.</param>
    /// <param name="cancellationToken">Cancels the notification.</param>
    Task OnDraftPrAsync(string agentId, string branch, int number, string url, CancellationToken cancellationToken);
}
