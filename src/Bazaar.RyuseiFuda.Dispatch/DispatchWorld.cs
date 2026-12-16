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
    IAgentStore agents,
    IGcMembershipSource members,
    IInboxStore inbox,
    IAgentWakeGate? wakeGate,
    int maxCards = 500) : IDispatchWorld
{
    /// <inheritdoc />
    public async Task<(IReadOnlyList<DispatchCard> Cards, IReadOnlySet<Guid> BusyAgents)> ReadBoardsAsync(
        IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        // Two statements for the whole pass, whatever the number of boards and cards: the Ready, unowned, unblocked cards (capped), and
        // the owners of In progress cards (at most one row per agent).
        var ready = await tasks.ListByStateAsync(new TaskStateQuery([.. projectIds], TaskState.Ready, maxCards, UnownedOnly: true, UnblockedOnly: true), ct).ConfigureAwait(false);
        var cards = ready.Select(r => new DispatchCard(r.Id, r.ProjectId, r.OriginGcId, r.Version, r.CreatedAt)).ToList();
        var busy = (await tasks.ListOwnersInStateAsync([.. projectIds], TaskState.InProgress, ct).ConfigureAwait(false)).ToHashSet();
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
