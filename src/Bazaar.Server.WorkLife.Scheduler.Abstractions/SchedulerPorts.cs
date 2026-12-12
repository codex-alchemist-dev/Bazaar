namespace Bazaar.Server.WorkLife.Scheduler.Abstractions;

// Ports the shift scheduler reads and writes (docs/design/09, "Schedule calculator", "Availability machine" and "Drain and handover").
// The repositories for agent_schedule and availability (doc 09 WP3) and the drain checklist (WP5) implement these later.

/// <summary>
/// A time-based break policy, read from the <c>breaks</c> object of the schedule model (doc 09): after <see cref="Window"/> of
/// unbroken shift the agent takes a break of <see cref="Length"/>. The doc's field names are <c>windowHours</c> and
/// <c>lengthMin</c>; reading them as "break every window, for length" is an interpretation of a PROPOSED item.
/// </summary>
public sealed record BreakPolicy
{
    /// <summary>Creates a policy. Throws <see cref="ArgumentOutOfRangeException"/> for a non-positive window or length.</summary>
    public BreakPolicy(TimeSpan window, TimeSpan length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(length, TimeSpan.Zero);
        Window = window;
        Length = length;
    }

    /// <summary>Continuous time on shift before a break is due.</summary>
    public TimeSpan Window { get; }

    /// <summary>How long the break lasts.</summary>
    public TimeSpan Length { get; }
}

/// <summary>One agent as the scheduler sees it: its schedule, the calendar events that affect it and an optional break policy.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Schedule">Shifts, curfew and IANA zone.</param>
/// <param name="Events">Calendar events for this agent (doc 24). Only those that affect availability change anything.</param>
/// <param name="Breaks">Optional break policy; null means no scheduled breaks.</param>
public sealed record AgentShiftEntry(
    Guid AgentId,
    AgentSchedule Schedule,
    IReadOnlyList<CalendarEvent> Events,
    BreakPolicy? Breaks = null);

/// <summary>The agents to schedule, with their schedules and calendar events. Doc 09 WP3 and WP8 give the durable implementation.</summary>
public interface IAgentScheduleSource
{
    /// <summary>Returns every agent that has a schedule right now.</summary>
    ValueTask<IReadOnlyList<AgentShiftEntry>> ListAsync(CancellationToken ct);
}

/// <summary>The last known availability state per agent, so a restart resumes from it (doc 09, "Behaviour and edge cases").</summary>
public interface IAvailabilityStateStore
{
    /// <summary>Returns the stored state, or null when the agent has none.</summary>
    ValueTask<AvailabilityMachineState?> LoadAsync(Guid agentId, CancellationToken ct);

    /// <summary>Stores the state after a change.</summary>
    ValueTask SaveAsync(Guid agentId, AvailabilityMachineState state, CancellationToken ct);
}

/// <summary>
/// The drain checklist gate (doc 09, "Drain"). While an agent is DRAINING the scheduler asks it each tick; DRAINING ends when it
/// answers true. The checklist itself (WP5) is not built, so the default answers true at once.
/// </summary>
public interface IDrainGate
{
    /// <summary>Returns true when the agent's drain checklist is complete.</summary>
    ValueTask<bool> IsDrainCompleteAsync(Guid agentId, CancellationToken ct);
}

/// <summary>
/// The calendar events that affect agents' availability (docs/design/09 WP8, docs/design/24). A vacation block in the Company Calendar is how
/// an agent goes on vacation: the scheduler reads these events with each agent's schedule and moves the agent to VACATION while one is active.
/// The calendar module provides the implementation; with none registered, no agent has a calendar event.
/// </summary>
public interface IAgentCalendarEvents
{
    /// <summary>
    /// The events that matter to each agent at <paramref name="now"/> (confirmed rows of the agent, plus company-wide vacations), keyed by agent.
    /// An agent with nothing is absent from the result. Events already over are not needed.
    /// </summary>
    ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<CalendarEvent>>> ListForAsync(IReadOnlyCollection<Guid> agentIds, DateTimeOffset now, CancellationToken ct);
}

/// <summary>What an emergency call-in did (docs/design/09, "Emergency override").</summary>
public enum EmergencyOutcome
{
    /// <summary>The agent was on vacation and is now on shift for the rest of the vacation.</summary>
    BypassedVacation,

    /// <summary>The agent was off shift or in curfew and is now on shift until its next scheduled change.</summary>
    BypassedOffShift,

    /// <summary>The agent was on a break and the break was cut short.</summary>
    BypassedBreak,

    /// <summary>The agent was already on shift. Nothing changed.</summary>
    AlreadyOnShift,

    /// <summary>The operator's setting for curfew or break says the emergency does not bypass it. Nothing changed.</summary>
    NotBypassed,

    /// <summary>The scheduler does not know the agent. Nothing changed.</summary>
    UnknownAgent,
}

/// <summary>
/// The owner <c>emergency</c> bypass (docs/design/09 WP10, DECIDED C35). The interrupt module's observer calls it when an owner interrupt tagged
/// <c>emergency</c> is pushed. It never clears a provider block.
/// </summary>
public interface IEmergencyBypass
{
    /// <summary>Brings the agent on shift now. Idempotent for an agent that is already on shift.</summary>
    /// <param name="agentId">The agent the interrupt is for.</param>
    /// <param name="bypassCurfew">Whether an emergency bypasses curfew and time outside the shift (<c>schedule.emergency_bypasses_curfew</c>).</param>
    /// <param name="bypassBreak">Whether an emergency bypasses a break (<c>schedule.emergency_bypasses_break</c>).</param>
    /// <param name="ct">Cancellation.</param>
    ValueTask<EmergencyOutcome> BypassAsync(Guid agentId, bool bypassCurfew, bool bypassBreak, CancellationToken ct);
}
