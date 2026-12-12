using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// Reads an agent's open cards from the task store: every project's tasks and edges, filtered to the agent as owner. Two queries per
/// project; fine for a handful of projects, and replaced by doc 12's <c>IAgentCardReader</c> once that merges.
/// </summary>
public sealed class KanbanHandoverCardSource(IKanbanTaskStore store) : IHandoverCardSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<HandoverCard>> ListOpenAsync(Guid agentId, CancellationToken ct)
    {
        var cards = new List<HandoverCard>();
        foreach (var projectId in await store.ListProjectIdsAsync(ct).ConfigureAwait(false))
        {
            var tasks = await store.ListByProjectAsync(projectId, ct).ConfigureAwait(false);
            if (!tasks.Any(t => t.OwnerAgentId == agentId && IsOpen(t.State)))
            {
                continue;
            }

            var byId = tasks.ToDictionary(t => t.Id);
            var edges = await store.ListEdgesForProjectAsync(projectId, ct).ConfigureAwait(false);
            foreach (var task in tasks.Where(t => t.OwnerAgentId == agentId && IsOpen(t.State)))
            {
                var blockers = edges
                    .Where(e => e.BlockedId == task.Id && byId.TryGetValue(e.BlockerId, out var b) && b.State is not (TaskState.Done or TaskState.Withdrawn))
                    .Select(e => byId[e.BlockerId].Title)
                    .ToList();
                cards.Add(new HandoverCard(task.Id, task.Title, task.State, task.OriginGcId, task.UpdatedAt, blockers));
            }
        }

        return cards;
    }

    private static bool IsOpen(TaskState state) => state is TaskState.Backlog or TaskState.Ready or TaskState.InProgress or TaskState.Review;
}
