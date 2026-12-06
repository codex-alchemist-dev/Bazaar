using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// The GC's part of the Constellation graph (doc 19, Data and interfaces): one <c>gc</c> node per group chat and a <c>parent</c>
/// edge from a nested GC to the GC it hangs under. Thinking GCs produce no nodes. A GC is visible to its current members and to the
/// owner only, which covers DMs (two-member GCs). The node carries the GC title (a DM title shows to its members and the owner, doc 19); no message body is read.
/// </summary>
public sealed class GcGraphContributor(NpgsqlDataSource dataSource) : IConstellationGraphContributor
{
    private const string _nodesSql = """
        SELECT g.gc_id, g.parent_gc_id, g.title
        FROM gc g
        WHERE g.type_key <> 'thinking'
          AND ($1 OR g.gc_id IN (SELECT m.gc_id FROM gc_member_current m WHERE m.principal_id = $2 AND m.left_seq IS NULL))
        ORDER BY g.gc_id
        """;

    /// <inheritdoc />
    public async Task<GraphContribution> GetContributionAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        var hasPrincipal = GraphViewerPrincipal.TryGetAgentId(viewer, out var principal);
        if (!viewer.IsOwner && !hasPrincipal)
        {
            return GraphContribution.Empty;
        }

        await using var command = dataSource.CreateCommand(_nodesSql);
        command.Parameters.AddWithValue(viewer.IsOwner);
        command.Parameters.AddWithValue(hasPrincipal ? principal : Guid.Empty);

        var nodes = new List<GraphNode>();
        var parents = new List<(Guid Child, Guid Parent)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetGuid(0);
            nodes.Add(new GraphNode(id.ToString("D"), GraphNodeKind.Gc, reader.GetString(2)));
            if (!await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false))
            {
                parents.Add((id, reader.GetGuid(1)));
            }
        }

        // The merge drops a parent edge whose parent the viewer cannot see, so a hidden GC is never revealed through a child.
        var edges = parents.Select(p => new GraphEdge(p.Child.ToString("D"), p.Parent.ToString("D"), GraphEdgeKind.Parent)).ToArray();
        return new GraphContribution(nodes, edges);
    }
}
