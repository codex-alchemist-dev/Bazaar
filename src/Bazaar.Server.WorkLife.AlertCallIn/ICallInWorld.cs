namespace Bazaar.Server.WorkLife.AlertCallIn;

/// <summary>A red alert as the pass sees it: ids and times only.</summary>
/// <param name="AlertId">The alert.</param>
/// <param name="Kind">Producer kind token.</param>
/// <param name="SubjectAgentId">The agent that owns the alert's subject, when the producer named one.</param>
/// <param name="OwningRole">The role that acts on the alert, when it is not the owner.</param>
/// <param name="RaiseTimes">When the alert was opened, raised, escalated or reminded (the repeats of doc 09).</param>
/// <param name="Open">True while the alert is Open (not acknowledged, snoozed, resolved or expired).</param>
public sealed record RedAlertFacts(Guid AlertId, string Kind, Guid? SubjectAgentId, string? OwningRole, IReadOnlyList<DateTimeOffset> RaiseTimes, bool Open);

/// <summary>An agent as the pass sees it.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Retired">True for a retired agent: never called in.</param>
/// <param name="OnVacation">True while the agent is on VACATION: never called in (doc 09).</param>
public sealed record CallInAgent(Guid AgentId, bool Retired, bool OnVacation);

/// <summary>Everything the pass touches. The production world reads the Alerts store and the agent, inbox, lease and availability ports.</summary>
public interface ICallInWorld
{
    /// <summary>Every live red alert that names an owner, with its repeat times.</summary>
    Task<IReadOnlyList<RedAlertFacts>> ListRedAlertsAsync(CancellationToken ct);

    /// <summary>The alert's current facts, or null when it is gone.</summary>
    Task<RedAlertFacts?> GetAlertAsync(Guid alertId, CancellationToken ct);

    /// <summary>The first active agent whose role is <paramref name="role"/>, or null.</summary>
    Task<Guid?> AgentForRoleAsync(string role, CancellationToken ct);

    /// <summary>The agent, or null when it does not exist.</summary>
    Task<CallInAgent?> GetAgentAsync(Guid agentId, CancellationToken ct);

    /// <summary>The agent's cover (doc 09 WP6), or null.</summary>
    Task<Guid?> CoverOfAsync(Guid agentId, CancellationToken ct);

    /// <summary>Writes the call-in wake. False when the same wake exists already (a no-op).</summary>
    Task<bool> EnqueueWakeAsync(Guid agentId, Guid alertId, CancellationToken ct, int ordinal = 1);

    /// <summary>True while the call-in wake for the alert is still pending for the agent.</summary>
    Task<bool> IsWakePendingAsync(Guid agentId, Guid alertId, CancellationToken ct, int ordinal = 1);

    /// <summary>True while the agent holds a live turn lease.</summary>
    Task<bool> HasLiveTurnAsync(Guid agentId, CancellationToken ct);

    /// <summary>Moves a Resting agent to Active so the wake loop can read its inbox.</summary>
    Task ClockInAsync(Guid agentId, CancellationToken ct);

    /// <summary>Puts the agent back in line with its own schedule: Resting when it may not wake without the override.</summary>
    Task ClockOutAsync(Guid agentId, CancellationToken ct);

    /// <summary>Writes the GC line and the audit entry for a call-in or a release (ids only).</summary>
    Task RecordAsync(CallInNote note, CancellationToken ct);
}

/// <summary>One call-in or release, for the GC event and the audit entry.</summary>
/// <param name="Kind"><c>called_in</c>, <c>released</c> or <c>skipped</c>.</param>
/// <param name="AlertId">The alert.</param>
/// <param name="AgentId">The agent called in or released, or null.</param>
/// <param name="Ordinal">1 for the first call-in of the alert, 2 for the second (doc 09).</param>
/// <param name="Reason">Short token: <c>primary</c>, <c>cover</c>, <c>alert_closed</c>, <c>turn_done</c>, <c>no_agent</c>, <c>vacation</c>.</param>
public sealed record CallInNote(string Kind, Guid AlertId, Guid? AgentId, string Reason, int Ordinal = 1);
