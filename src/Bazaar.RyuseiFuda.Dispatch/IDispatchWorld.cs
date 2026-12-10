namespace Bazaar.RyuseiFuda.Dispatch;

/// <summary>A Ready card with no assignee and no unfinished blocker.</summary>
public sealed record DispatchCard(Guid TaskId, Guid ProjectId, Guid OriginGcId, long Version, DateTimeOffset CreatedAt);

/// <summary>An agent that may be offered work.</summary>
public sealed record DispatchAgent(Guid AgentId, string? Role);

/// <summary>A card as the pass re-reads it to see whether an offer was taken.</summary>
public sealed record DispatchCardState(bool IsReady, Guid? OwnerAgentId, long Version);

/// <summary>The result of an assign through the task service.</summary>
public enum DispatchAssignResult
{
    /// <summary>The assign was applied.</summary>
    Applied,

    /// <summary>The version was stale; nothing changed.</summary>
    Conflict,

    /// <summary>Refused or invalid; nothing changed.</summary>
    Refused,
}

/// <summary>What the dispatch pass reads and writes. The production adapter is <see cref="DispatchWorld"/>; tests use a fake.</summary>
public interface IDispatchWorld
{
    /// <summary>Cards that qualify for an offer on the served boards, plus the agents that already own an In progress card.</summary>
    Task<(IReadOnlyList<DispatchCard> Cards, IReadOnlySet<Guid> BusyAgents)> ReadBoardsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct);

    /// <summary>Agents that are in the <c>active</c> state.</summary>
    Task<IReadOnlyList<DispatchAgent>> ListActiveAgentsAsync(CancellationToken ct);

    /// <summary>Whether the agent is a current member of the GC.</summary>
    Task<bool> IsMemberAsync(Guid gcId, Guid agentId, CancellationToken ct);

    /// <summary>Whether the agent has due pending inbox items.</summary>
    Task<bool> HasDueInboxAsync(Guid agentId, CancellationToken ct);

    /// <summary>Whether the wake gate (doc 15) allows waking the agent.</summary>
    bool WakeAllowed(Guid agentId);

    /// <summary>Reads one card, or null when it is gone.</summary>
    Task<DispatchCardState?> GetCardAsync(Guid taskId, CancellationToken ct);

    /// <summary>Assigns (or, with a null agent, unassigns) as the system actor if the version still matches. Returns the new version when applied.</summary>
    Task<(DispatchAssignResult Result, long? Version)> AssignAsync(Guid taskId, Guid? agentId, long expectedVersion, CancellationToken ct);
}
