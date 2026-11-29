using Bazaar.Server.AgentSafety.Anomaly;

namespace Bazaar.Server.AgentSafety.AutoContainment;

/// <summary>Where an automatic containment stands.</summary>
public enum ContainmentRecordState
{
    /// <summary>Containment completed and has not been undone. Undo with a signed release is allowed until <see cref="ContainmentRecord.UndoUntil"/>.</summary>
    InForce,

    /// <summary>The owner undid the containment inside the window, with a signed release.</summary>
    Undone,

    /// <summary>The undo window elapsed while the containment was in force. Only the normal owner release path applies.</summary>
    WindowExpired,

    /// <summary>Containment was tried and did not complete. The agent may be partly contained; the owner was told.</summary>
    Failed,

    /// <summary>The agent was released by the normal owner path before the record was undone, so the record is history only.</summary>
    Released,
}

/// <summary>One automatic containment. Holds no alert detail and no message content.</summary>
/// <param name="Id">Record id.</param>
/// <param name="AgentId">The contained agent.</param>
/// <param name="RuleId">The rule whose alert triggered it.</param>
/// <param name="Severity">The alert's severity.</param>
/// <param name="ContainedAt">When containment completed (or, for a failed one, when the last attempt ended).</param>
/// <param name="UndoUntil">End of the undo window.</param>
/// <param name="State">Current state.</param>
public sealed record ContainmentRecord(
    Guid Id,
    string AgentId,
    string RuleId,
    AnomalySeverity Severity,
    DateTimeOffset ContainedAt,
    DateTimeOffset UndoUntil,
    ContainmentRecordState State);

/// <summary>
/// Durable record of automatic containments (agent_safety migration 0005). At most one record per agent is
/// <see cref="ContainmentRecordState.InForce"/> at a time.
/// </summary>
public interface IContainmentRecordStore
{
    /// <summary>Stores a record. Returns false, storing nothing, when it is InForce and the agent already has an InForce record.</summary>
    Task<bool> TryAddAsync(ContainmentRecord record, CancellationToken ct = default);

    /// <summary>The agent's most recent record by <see cref="ContainmentRecord.ContainedAt"/>, or null.</summary>
    Task<ContainmentRecord?> GetLatestAsync(string agentId, CancellationToken ct = default);

    /// <summary>Moves a record to <paramref name="target"/> only while it is in <paramref name="expected"/>. Returns whether it moved.</summary>
    Task<bool> TryTransitionAsync(Guid id, ContainmentRecordState expected, ContainmentRecordState target, CancellationToken ct = default);

    /// <summary>Marks every InForce record whose window ended at or before <paramref name="now"/> as WindowExpired. Returns how many.</summary>
    Task<int> ExpireDueAsync(DateTimeOffset now, CancellationToken ct = default);
}
