namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>State the Kanban edge rule needs: write-id claims and the edge set per graph with per-edge versions.</summary>
public interface IKanbanEdgeState
{
    /// <summary>Atomically claims a write id. Returns false when the id was already claimed.</summary>
    ValueTask<bool> TryClaimWriteAsync(Guid writeId, CancellationToken cancellationToken);

    /// <summary>The edges currently present in a graph.</summary>
    ValueTask<IReadOnlyCollection<KanbanEdge>> GetEdgesAsync(string graphId, CancellationToken cancellationToken);

    /// <summary>The version of one edge; 0 when the edge was never added or removed.</summary>
    ValueTask<long> GetEdgeVersionAsync(string graphId, KanbanEdge edge, CancellationToken cancellationToken);

    /// <summary>Stores whether an edge is present and its new version.</summary>
    ValueTask SetEdgeAsync(string graphId, KanbanEdge edge, bool present, long version, CancellationToken cancellationToken);
}
