using System.Collections.Concurrent;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Kodo.Incidents;

namespace Bazaar.Server.Agents.IncidentFreeze;

/// <summary>
/// The agents' part of the Kodo incident freeze (doc 46 section 16.3 item 2). While an incident is open no agent is woken, so no turn
/// starts and nothing high-impact begins; a denied agent keeps its inbox items and picks them up when the incident exits. It is both the
/// <see cref="IKodoFreezeListener"/> the incident module calls and the <see cref="IAsyncAgentWakeGate"/> the wake loop asks, over one
/// in-memory set of open incident ids. Applying and releasing are idempotent. The set is rebuilt after a restart by the incident module's
/// recovery pass, which applies the freeze again for every open incident.
/// </summary>
public sealed class AgentIncidentFreeze : IKodoFreezeListener, IAsyncAgentWakeGate
{
    /// <summary>The wake-denial reason, a code and never content.</summary>
    public const string Reason = "kodo_incident_freeze";

    private readonly ConcurrentDictionary<string, byte> _open = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Name => "agents.wake";

    /// <summary>True while at least one incident holds the freeze.</summary>
    public bool IsFrozen => !_open.IsEmpty;

    /// <inheritdoc />
    public ValueTask ApplyAsync(string incidentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        _open[incidentId] = 0;
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ReleaseAsync(string incidentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incidentId);
        _open.TryRemove(incidentId, out _);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<WakeGateDecision> CheckAsync(Guid agentId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(IsFrozen ? WakeGateDecision.Deny(Reason) : WakeGateDecision.Allow);
}
