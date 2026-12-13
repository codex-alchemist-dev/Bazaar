namespace Bazaar.RyuseiFuda.Revive;

/// <summary>An In progress card with an agent owner.</summary>
public sealed record ReviveCard(Guid TaskId, Guid OwnerAgentId, long Version, DateTimeOffset UpdatedAt, Guid? OriginGcId = null, string? Title = null);

/// <summary>What the resume pass reads and writes. The production adapter is <see cref="ReviveWorld"/>; tests use a fake.</summary>
public interface IReviveWorld
{
    /// <summary>In progress cards with an agent owner on the served boards (all boards when the list is empty).</summary>
    Task<IReadOnlyList<ReviveCard>> ReadInProgressAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct);

    /// <summary>Whether the agent is in the <c>active</c> state (a resting agent is off shift).</summary>
    Task<bool> IsActiveAsync(Guid agentId, CancellationToken ct);

    /// <summary>Whether the agent has any pending or claimed inbox item.</summary>
    Task<bool> HasQueuedWorkAsync(Guid agentId, CancellationToken ct);

    /// <summary>Whether the wake gate (doc 15 kill switch) allows waking the agent.</summary>
    bool WakeAllowed(Guid agentId);

    /// <summary>
    /// Hands a stalled card back: moves it In progress to Ready as the system actor with <paramref name="reason"/>, which clears the owner.
    /// False when the version is stale or the move was refused.
    /// </summary>
    Task<bool> ReassignAsync(Guid taskId, long expectedVersion, string reason, CancellationToken ct);

    /// <summary>Writes the resume wake keyed <c>kanban:resume:&lt;task&gt;:&lt;n&gt;</c>. False when that key already exists.</summary>
    Task<bool> EnqueueReviveAsync(Guid agentId, Guid taskId, int n, CancellationToken ct);
}
