using Bazaar.RyuseiFuda.Orrery;

namespace Bazaar.RyuseiFuda.PlanningRound;

/// <summary>An active agent with its role, for choosing the planner and the participants.</summary>
public sealed record PlannerCandidate(Guid AgentId, DateTimeOffset CreatedAt, string? Role = null);

/// <summary>What the planning pass reads and writes. The production adapter is <see cref="PlanningWorld"/>; tests use a fake.</summary>
public interface IPlanningWorld
{
    /// <summary>Agents in the <c>active</c> state whose role equals one of <paramref name="roles"/> (case-insensitive).</summary>
    Task<IReadOnlyList<PlannerCandidate>> ListActiveAgentsAsync(IReadOnlyCollection<string> roles, CancellationToken ct);

    /// <summary>The states of the agent's triggers that carry <paramref name="purpose"/>, whatever their state.</summary>
    Task<IReadOnlyList<RyuseiTriggerState>> TriggerStatesAsync(Guid agentId, string purpose, CancellationToken ct);

    /// <summary>Creates the interval, new-GC trigger with the planner as creator and only target; the participants join the new GC as member agents and are not woken. Returns true when it was created.</summary>
    Task<bool> CreateAsync(Guid plannerId, IReadOnlyList<Guid> participantIds, TimeSpan every, string purpose, DateTimeOffset now, CancellationToken ct);
}
