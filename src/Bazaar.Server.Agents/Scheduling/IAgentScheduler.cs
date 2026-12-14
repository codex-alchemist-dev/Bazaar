namespace Bazaar.Server.Agents.Scheduling;

/// <summary>
/// Decides which agents run a turn now (doc 06, "Base choice"). The wake loop calls <see cref="RunOnceAsync"/> once per poll.
/// The first implementation is <see cref="InboxAgentScheduler"/> (a plain loop over the Postgres inbox); another scheduler
/// (for example an Orleans-based one) replaces it by registering another implementation of this interface.
/// </summary>
public interface IAgentScheduler
{
    /// <summary>Runs one pass: starts a turn for each agent that has due work and is allowed to wake.</summary>
    Task<AgentSchedulerPass> RunOnceAsync(CancellationToken ct);
}

/// <summary>
/// What one pass did. <see cref="AgentsDue"/> counts the agents the pass read as having due work. Every other count
/// partitions that set: a turn started, or an agent skipped for one reason (the kill switch, an <see cref="IAsyncAgentWakeGate"/> such as the Constitution gate, the work-life schedule or a provider limit,
/// the loop guard, a lease held elsewhere, nothing due by the time the turn was started, or an error). Errors never stop the pass.
/// <c>DueBacklog</c> is the due-backlog gauge: how many due agents (that no turn is already running for) this pass left for a later one because of
/// <c>MaxAgentsPerPass</c>, counted from one look-ahead of the cap plus the running turns, so it is a lower bound. <c>AgentsInFlight</c> is the turns still running.
/// </summary>
public sealed record AgentSchedulerPass(
    int AgentsDue,
    int TurnsStarted,
    int SkippedByGuard,
    int SkippedLeaseNotAcquired,
    int SkippedNothingDue,
    int Errors,
    int SkippedByKillSwitch = 0,
    int SkippedByAvailability = 0,
    int SkippedByAsyncGate = 0,
    int DueBacklog = 0,
    int AgentsInFlight = 0)
{
    /// <summary>A pass that found no due agents.</summary>
    public static AgentSchedulerPass Empty { get; } = new(0, 0, 0, 0, 0, 0);
}
