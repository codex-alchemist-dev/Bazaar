using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.OfflineSync.Rules;

namespace Bazaar.Server.OfflineSync.Kanban;

/// <summary>
/// The Kanban side of an offline status merge (doc 56 section 5 item 3, doc 12 transition table; PROPOSED). An offline status write
/// carries no actor, reason or links, so it may apply only a move the table lists whose guards need none of those: Backlog to Ready
/// and Ready to In progress, and then only while every blocker is Done (Blocked is derived and is never merged). Every other listed
/// move needs facts the offline write cannot evidence (a reason, review links, a reviewer, a gate) and is refused with a reason, so
/// the device replays it online through <c>kanban.transition</c>. A task the store does not know is refused. This never writes.
/// </summary>
public sealed class KanbanTransitionChecker(IKanbanTaskStore tasks) : ITransitionChecker
{
    /// <inheritdoc />
    public async ValueTask<TransitionDecision> CheckAsync(string taskId, string? fromStatus, string toStatus, CancellationToken cancellationToken)
    {
        if (!TryParse(toStatus, out var to) || to == TaskState.Withdrawn)
        {
            return new TransitionDecision(false, "Unknown status; Blocked is derived and Withdrawn is import-only.");
        }

        // A task with no status yet has nothing to move from: only the table's first column is a legal first value.
        if (fromStatus is null)
        {
            return to == TaskState.Backlog ? new TransitionDecision(true) : new TransitionDecision(false, "A new task starts in Backlog.");
        }

        if (!TryParse(fromStatus, out var from))
        {
            return new TransitionDecision(false, "The current status is not a known Kanban state.");
        }

        if (from == to)
        {
            return new TransitionDecision(true);
        }

        if (!TaskTransitionRules.IsListed(from, to))
        {
            return new TransitionDecision(false, "The Kanban transition table has no such move.");
        }

        if (!(from == TaskState.Backlog && to == TaskState.Ready) && !(from == TaskState.Ready && to == TaskState.InProgress))
        {
            return new TransitionDecision(false, "This move needs a reason, links or a reviewer, which an offline write cannot carry. Make it online.");
        }

        if (!Guid.TryParse(taskId, out var id) || await tasks.GetTaskAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return new TransitionDecision(false, "Unknown task.");
        }

        foreach (var edge in await tasks.ListBlockersAsync(id, cancellationToken).ConfigureAwait(false))
        {
            var blocker = await tasks.GetTaskAsync(edge.BlockerId, cancellationToken).ConfigureAwait(false);
            if (blocker is not null && blocker.State is not (TaskState.Done or TaskState.Withdrawn))
            {
                return new TransitionDecision(false, "A blocker is not Done.");
            }
        }

        return new TransitionDecision(true);
    }

    private static bool TryParse(string value, out TaskState state) =>
        Enum.TryParse(value.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out state)
        && Enum.IsDefined(state);
}
