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
