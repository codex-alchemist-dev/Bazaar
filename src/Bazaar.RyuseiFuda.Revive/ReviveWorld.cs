using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Scheduling;

namespace Bazaar.RyuseiFuda.Revive;

/// <summary>The production <see cref="IReviveWorld"/>: boards through <see cref="TaskService"/>, agents and the inbox through their ports.</summary>
public sealed class ReviveWorld(TaskService tasks, IAgentStore agents, IInboxStore inbox, IAgentWakeGate? wakeGate, int maxCards = 500) : IReviveWorld
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ReviveCard>> ReadInProgressAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        // One bounded statement; the longest-idle cards come first, which are the ones a pass acts on.
        var rows = await tasks.ListByStateAsync(new TaskStateQuery([.. projectIds], TaskState.InProgress, maxCards, OldestUpdateFirst: true), ct).ConfigureAwait(false);
        return [.. rows.Where(r => r.OwnerAgentId is not null).Select(r => new ReviveCard(r.Id, r.OwnerAgentId!.Value, r.Version, r.UpdatedAt, r.OriginGcId, r.Title))];
    }

    /// <inheritdoc />
    public async Task<bool> IsActiveAsync(Guid agentId, CancellationToken ct) =>
        await agents.GetAsync(agentId, ct).ConfigureAwait(false) is { State: AgentState.Active };

    /// <inheritdoc />
    public async Task<bool> HasQueuedWorkAsync(Guid agentId, CancellationToken ct) =>
        // Queued work is a claimed item or a pending item that is already due. A pending digest row waits for the next digest
        // time (hours away), so it is not work the agent will do now and must not hold back a stalled card's re-wake.
        (await inbox.PeekDueAsync(agentId, 1, ct).ConfigureAwait(false)).Count > 0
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
