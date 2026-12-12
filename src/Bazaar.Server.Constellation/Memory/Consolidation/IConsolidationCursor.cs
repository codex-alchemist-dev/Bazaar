namespace Bazaar.Server.Constellation.Memory.Consolidation;

/// <summary>
/// Where an agent's next consolidation run starts (docs/design/08-memory-system.md section 7.1): the greatest episode note id a completed run has
/// consumed. Episode ids are ULIDs, so id order is time order. The cursor is derived state; losing it re-reads old episodes and loses none.
/// </summary>
public interface IConsolidationCursor
{
    /// <summary>The greatest consumed episode id, or null when the agent has had no completed run.</summary>
    Task<string?> GetAsync(string agentId, CancellationToken ct);

    /// <summary>Moves the cursor forward to <paramref name="episodeId"/>. It never moves back: a smaller id leaves it where it is.</summary>
    Task AdvanceAsync(string agentId, string episodeId, CancellationToken ct);
}
