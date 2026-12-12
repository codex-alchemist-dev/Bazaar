namespace Bazaar.Server.WorkLife.Cover;

/// <summary>A mention waiting for an agent that cannot answer it (retired, on vacation, over its quota).</summary>
public sealed record CoverItem(Guid ItemId, Guid AgentId, string AgentName, Guid GcId, long Seq, string Reason);

/// <summary>What the cover pass reads and writes. The production adapter is <see cref="CoverWorld"/>; tests use a fake.</summary>
public interface ICoverWorld
{
    /// <summary>Due pending mentions that name a GC, for agents that are unavailable for cover, in item id order (uuidv7, so oldest first), at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<CoverItem>> ListWaitingMentionsAsync(int limit, CancellationToken ct);

    /// <summary>The cover for the agent (<see cref="ICoverResolver"/>), or null.</summary>
    Task<Guid?> ResolveCoverAsync(Guid agentId, CancellationToken ct);

    /// <summary>The cover's name and whether it is an active member of the GC (a member may be mentioned there).</summary>
    Task<(string Name, bool IsMember)> CoverInGcAsync(Guid coverId, Guid gcId, CancellationToken ct);

    /// <summary>Posts the visible hand-over message in the item's GC, mentioning the cover. True when it is in the GC (a repeat counts).</summary>
    Task<bool> PostHandOverAsync(CoverItem item, Guid coverId, string coverName, string key, CancellationToken ct);

    /// <summary>Posts the notice (nobody mentioned) in the item's GC. True when it is in the GC.</summary>
    Task<bool> PostNoticeAsync(CoverItem item, string key, CancellationToken ct);

    /// <summary>Marks the primary's item done so it does not answer twice. False when it was no longer pending.</summary>
    Task<bool> CompleteAsync(CoverItem item, CancellationToken ct);
}
