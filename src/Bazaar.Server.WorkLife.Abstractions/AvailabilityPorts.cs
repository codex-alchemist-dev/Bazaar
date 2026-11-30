namespace Bazaar.Server.WorkLife;

/// <summary>
/// Whether an agent may be woken right now (docs/design/09, "Availability states"; docs/design/06, "Lifecycle"). An agent that is
/// off shift, on a break, on vacation, or blocked by a provider limit is Resting: it keeps its inbox items and is not woken.
/// </summary>
/// <param name="CanWake">True when the agent is on shift and no provider limit blocks it.</param>
/// <param name="Reason">Why the agent is Resting, for logs and the owner's view. Null when it can wake.</param>
/// <param name="ResumesAt">When the block is expected to end, when known. Null when it can wake or the end is not known.</param>
/// <param name="Draining">True while the agent finishes in-flight work before it rests. It is not woken, but it is not yet Resting.</param>
public readonly record struct AgentWakeAvailability(bool CanWake, string? Reason, DateTimeOffset? ResumesAt, bool Draining = false)
{
    /// <summary>The agent may be woken.</summary>
    public static AgentWakeAvailability Available { get; } = new(true, null, null);

    /// <summary>The agent is Resting for <paramref name="reason"/>.</summary>
    public static AgentWakeAvailability Resting(string reason, DateTimeOffset? resumesAt = null) => new(false, reason, resumesAt);

    /// <summary>The agent is finishing in-flight work and takes no new wake.</summary>
    public static AgentWakeAvailability FinishingWork() => new(false, "draining", null, true);
}

/// <summary>Answers whether an agent may be woken. The wake loop asks it before it starts a turn.</summary>
public interface IAgentAvailabilityReader
{
    /// <summary>
    /// The agent's current availability. An agent with no schedule yet gets the default schedule first, so a freshly hired agent
    /// is never left without one.
    /// </summary>
    ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct);
}

/// <summary>Writes an agent's schedule when it is hired (docs/design/09, "Schedule model": a new agent starts with the default shift and curfew).</summary>
public interface IAgentScheduleProvisioner
{
    /// <summary>
    /// Gives the agent the default schedule if it has none. Idempotent: an agent that already has a schedule keeps it, including one
    /// the owner edited.
    /// </summary>
    ValueTask EnsureScheduleAsync(Guid agentId, CancellationToken ct);
}

/// <summary>
/// The provider-capacity block per agent, fed by the gateway's quota facts (docs/design/09, "Quota signals"; docs/design/06,
/// "Concurrency": RateLimited or SpendCapped moves the agent to Resting).
/// </summary>
public interface IAgentCapacityStore
{
    /// <summary>Marks the agent blocked until <paramref name="until"/>. <paramref name="reason"/> is the true cause, shown to the owner.</summary>
    ValueTask BlockAsync(Guid agentId, DateTimeOffset until, string reason, CancellationToken ct);

    /// <summary>Clears the agent's capacity block. A no-op when there is none.</summary>
    ValueTask ClearAsync(Guid agentId, CancellationToken ct);
}
