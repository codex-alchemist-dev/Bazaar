namespace Bazaar.Server.WorkLife;

/// <summary>
/// States of the availability machine (doc 09, "Availability states"). Named apart from
/// <see cref="AvailabilityState"/>, which the schedule calculator produces.
/// </summary>
public enum AvailabilityMachineState
{
    /// <summary>Working inside a shift.</summary>
    OnShift,

    /// <summary>Finishing in-flight work and writing the handover note.</summary>
    Draining,

    /// <summary>Taking a break after a drain.</summary>
    Break,

    /// <summary>Outside every shift, or in curfew.</summary>
    Off,

    /// <summary>Covered by a vacation grant or a provider spend cap with no allowed source left.</summary>
    Vacation,
}

/// <summary>
/// Overlays that sit on top of the state. An overlay never changes the state.
/// </summary>
public abstract record AvailabilityOverlay
{
    /// <summary>Provider rate limit: the agent is throttled until the wait ends.</summary>
    /// <param name="Until">When the throttle is expected to end.</param>
    public sealed record Throttled(DateTimeOffset Until) : AvailabilityOverlay;

    /// <summary>A cover agent is answering for this agent.</summary>
    /// <param name="CoverAgentId">The agent covering for this one.</param>
    public sealed record Covered(string CoverAgentId) : AvailabilityOverlay;

    /// <summary>The agent is in the Psych Ward (doc 26, section 1): BREAK with overlay WARD until discharge.</summary>
    /// <param name="StayId">The ward stay this overlay belongs to.</param>
    public sealed record Ward(string StayId) : AvailabilityOverlay;
}

/// <summary>
/// Availability of one agent at one point in its machine's history.
/// </summary>
/// <param name="State">Current state.</param>
/// <param name="Overlays">Current overlays, at most one each of <see cref="AvailabilityOverlay.Throttled"/>, <see cref="AvailabilityOverlay.Covered"/> and <see cref="AvailabilityOverlay.Ward"/>.</param>
/// <param name="Version">Starts at 0 and increases by one on each accepted transition.</param>
/// <param name="Reason">Why the last accepted transition happened, or <c>initial</c>.</param>
/// <param name="ProviderResetAt">When the provider cap that caused the last vacation resets; null if none.</param>
public sealed record AvailabilitySnapshot(
    AvailabilityMachineState State,
    IReadOnlyList<AvailabilityOverlay> Overlays,
    long Version,
    string Reason,
    DateTimeOffset? ProviderResetAt = null);

/// <summary>
/// Idempotency key of an applied event: (agent, event name, scheduled instant).
/// </summary>
/// <param name="AgentId">Agent the event applies to.</param>
/// <param name="EventName">Name of the event type.</param>
/// <param name="ScheduledAt">Instant the event is scheduled for.</param>
public sealed record AvailabilityIdempotencyKey(string AgentId, string EventName, DateTimeOffset ScheduledAt);

/// <summary>
/// Result of applying one event. <see cref="Applied"/> is false for duplicates, invalid transitions and
/// events that need no state change; the snapshot is then the unchanged input.
/// </summary>
/// <param name="Snapshot">Snapshot after the event.</param>
/// <param name="Applied">True when the event was accepted and the version increased.</param>
/// <param name="Reason">Why the event was accepted or rejected.</param>
public sealed record AvailabilityTransition(AvailabilitySnapshot Snapshot, bool Applied, string Reason);
