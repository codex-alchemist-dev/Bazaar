namespace Bazaar.Server.Constellation.Memory;

/// <summary>Which memory edges the graph retriever expands through (docs/design/constellation-memory-graph.md). Pure, so it lives with the module.</summary>
public static class MemoryEdgeRules
{
    /// <summary>True for the edge kinds a retrieval follows from a hit to its neighbours.</summary>
    public static bool IsExpanding(MemoryEdgeKind kind) =>
        kind is MemoryEdgeKind.Link or MemoryEdgeKind.DerivedFrom or MemoryEdgeKind.Supersedes;
}
