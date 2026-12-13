using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Gc.Members;

namespace Bazaar.RyuseiFuda.Dispatch;

/// <summary>The production <see cref="IDispatchWorld"/>: boards and assigns through <see cref="TaskService"/>, agents, GC members and inbox through their ports.</summary>
public sealed class DispatchWorld(
    TaskService tasks,
    IBoardDirectoryReader boards,
    IAgentStore agents,
    IGcMembershipSource members,
    IInboxStore inbox,
    IAgentWakeGate? wakeGate) : IDispatchWorld
{
    private const string _ready = "ready";

    /// <inheritdoc />
    public async Task<(IReadOnlyList<DispatchCard> Cards, IReadOnlySet<Guid> BusyAgents)> ReadBoardsAsync(
        IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        var served = projectIds.Count > 0
            ? projectIds
            : [.. (await boards.ListBoardsAsync(ct).ConfigureAwait(false)).Select(b => b.BoardId)];
        var cards = new List<DispatchCard>();
        var busy = new HashSet<Guid>();
        foreach (var projectId in served)
        {
            var snapshot = await tasks.GetBoardSnapshotAsync(projectId, ct).ConfigureAwait(false);
            foreach (var card in snapshot.Cards)
            {
                if (card.State == KanbanText.ToSql(TaskState.InProgress) && card.OwnerAgentId is { } owner)
                {
                    busy.Add(owner);
                }
                else if (card.State == _ready && card.OwnerAgentId is null && card.UnfinishedBlockerIds.Count == 0)
                {
                    if (await tasks.GetTaskAsync(card.Id, ct).ConfigureAwait(false) is { } record)
                    {
                        cards.Add(new DispatchCard(record.Id, projectId, record.OriginGcId, record.Version, record.CreatedAt));
                    }
                }
            }
        }

        return (cards, busy);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DispatchAgent>> ListActiveAgentsAsync(CancellationToken ct)
    {
        var result = new List<DispatchAgent>();
        foreach (var listing in await agents.ListActiveAgentsAsync(ct).ConfigureAwait(false))
        {
            if (await agents.GetAsync(listing.AgentId, ct).ConfigureAwait(false) is { State: AgentState.Active })
            {
                result.Add(new DispatchAgent(listing.AgentId, listing.Role));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<bool> IsMemberAsync(Guid gcId, Guid agentId, CancellationToken ct)
    {
        var snapshot = await members.LoadAsync(gcId, ct).ConfigureAwait(false);
        return snapshot is not null && snapshot.Members.Any(m => m.PrincipalId == agentId && m.LeftSeq is null);
    }

    /// <inheritdoc />
    public async Task<bool> HasDueInboxAsync(Guid agentId, CancellationToken ct) =>
        (await inbox.PeekDueAsync(agentId, 1, ct).ConfigureAwait(false)).Count > 0;

    /// <inheritdoc />
    public bool WakeAllowed(Guid agentId) => wakeGate?.Check(agentId).Allowed ?? false;

    /// <inheritdoc />
    public async Task<DispatchCardState?> GetCardAsync(Guid taskId, CancellationToken ct) =>
        await tasks.GetTaskAsync(taskId, ct).ConfigureAwait(false) is { } t
            ? new DispatchCardState(t.State == TaskState.Ready, t.OwnerAgentId, t.Version)
            : null;

    /// <inheritdoc />
    public async Task<(DispatchAssignResult Result, long? Version)> AssignAsync(Guid taskId, Guid? agentId, long expectedVersion, CancellationToken ct)
    {
        var r = await tasks.AssignAsync(taskId, agentId, TaskActor.SystemActor, expectedVersion, new AssignOptions(Reason: "offered: Ready with no owner"), ct).ConfigureAwait(false);
        return r.Status switch
        {
            TransitionStatus.Applied => (DispatchAssignResult.Applied, r.Version),
            TransitionStatus.Conflict => (DispatchAssignResult.Conflict, null),
            _ => (DispatchAssignResult.Refused, null),
        };
    }
}
