namespace Bazaar.Server.WorkLife;

/// <summary>
/// Picks the agent that covers for an unavailable one (docs/design/09, "Cover", WP6). The assigned cover (<c>agent_schedule.cover_agent_id</c>)
/// comes first; with <c>auto</c> assignment an active agent with the same role and an overlapping shift is the fallback. The answer
/// never names the agent itself or a retired agent, and is null when nobody qualifies.
/// </summary>
public interface ICoverResolver
{
    /// <summary>The cover for <paramref name="agentId"/>, or null when there is none.</summary>
    ValueTask<Guid?> ResolveCoverAsync(Guid agentId, CancellationToken ct);
}

/// <summary>
/// Read side of the availability override (docs/design/09, "Red-alert call-in"): an agent that is called in for one open red alert may be
/// woken although it is off shift or on a break. Never true for VACATION. The override holds only while the alert stays open and the
/// call-in turn has not finished.
/// </summary>
public interface IAvailabilityOverrides
{
    /// <summary>True while the agent is called in.</summary>
    bool IsCalledIn(Guid agentId);
}

/// <summary>
/// An availability reader that can also answer without the call-in override. The reader the wake loop uses implements it when an override
/// source is registered; the call-in pass asks it for the agent's own state (is it on vacation, may it rest again) rather than the lifted one.
/// </summary>
public interface IAgentOwnAvailability
{
    /// <summary>The agent's availability from its schedule, breaks, vacation and capacity only.</summary>
    ValueTask<AgentWakeAvailability> GetOwnAsync(Guid agentId, CancellationToken ct);
}

/// <summary>
/// Read side of the drain wake allowance (docs/design/09, "Home GC and wrap-up turn"): while an agent is DRAINING it takes no new wake, except
/// the one wrap-up turn the handover module asks for. The availability reader lifts the draining block for an agent this says yes to. Only
/// a draining block is lifted: a plain rest, vacation and a provider capacity block are left alone.
/// </summary>
public interface IDrainWakeAllowance
{
    /// <summary>True while the agent may be woken although it is draining.</summary>
    bool AllowsDrainWake(Guid agentId);
}
