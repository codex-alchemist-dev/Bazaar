namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>Checks Kanban status transitions after a merge (doc 56 section 5, item 3; doc 12).</summary>
public interface ITransitionChecker
{
    /// <summary>Decides whether a task may move between two statuses.</summary>
    /// <param name="taskId">The task.</param>
    /// <param name="fromStatus">The current status, or null when none is set.</param>
    /// <param name="toStatus">The requested status.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    ValueTask<TransitionDecision> CheckAsync(string taskId, string? fromStatus, string toStatus, CancellationToken cancellationToken);
}
