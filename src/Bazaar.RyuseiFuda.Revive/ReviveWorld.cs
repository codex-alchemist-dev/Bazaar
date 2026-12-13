using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Scheduling;

namespace Bazaar.RyuseiFuda.Revive;

/// <summary>The production <see cref="IReviveWorld"/>: boards through <see cref="TaskService"/>, agents and the inbox through their ports.</summary>
public sealed class ReviveWorld(TaskService tasks, IBoardDirectoryReader boards, IAgentStore agents, IInboxStore inbox, IAgentWakeGate? wakeGate) : IReviveWorld
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviveCard>> ReadInProgressAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        var served = projectIds.Count > 0
            ? projectIds
            : [.. (await boards.ListBoardsAsync(ct).ConfigureAwait(false)).Select(b => b.BoardId)];
        var result = new List<ReviveCard>();
        foreach (var projectId in served)
        {
            var snapshot = await tasks.GetBoardSnapshotAsync(projectId, ct).ConfigureAwait(false);
            foreach (var card in snapshot.Cards)
            {
                if (card.State != KanbanText.ToSql(TaskState.InProgress) || card.OwnerAgentId is not { } owner)
                {
                    continue;
                }

                if (await tasks.GetTaskAsync(card.Id, ct).ConfigureAwait(false) is { State: TaskState.InProgress } record)
                {
                    result.Add(new ReviveCard(record.Id, owner, record.Version, record.UpdatedAt, record.OriginGcId, record.Title));
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<bool> IsActiveAsync(Guid agentId, CancellationToken ct) =>
        await agents.GetAsync(agentId, ct).ConfigureAwait(false) is { State: AgentState.Active };

    /// <inheritdoc />
    public async Task<bool> HasQueuedWorkAsync(Guid agentId, CancellationToken ct) =>
        await inbox.CountAsync(agentId, InboxState.Pending, ct).ConfigureAwait(false) > 0
        || await inbox.CountAsync(agentId, InboxState.Claimed, ct).ConfigureAwait(false) > 0;

    /// <inheritdoc />
    public bool WakeAllowed(Guid agentId) => wakeGate?.Check(agentId).Allowed ?? false;

    /// <inheritdoc />
    public async Task<bool> ReassignAsync(Guid taskId, long expectedVersion, string reason, CancellationToken ct) =>
        (await tasks.TransitionAsync(taskId, TaskState.Ready, TaskActor.SystemActor, reason, expectedVersion, ct).ConfigureAwait(false)).Status == TransitionStatus.Applied;

    /// <inheritdoc />
    public Task<bool> EnqueueReviveAsync(Guid agentId, Guid taskId, int n, CancellationToken ct) =>
        inbox.EnqueueAsync(
            new InboxEnqueue(agentId, InboxKind.Assignment, checked((short)InboxPriority.Rank(InboxKind.Assignment)), SourceRef: ReviveKey.Build(taskId, n)),
            ct);
}
