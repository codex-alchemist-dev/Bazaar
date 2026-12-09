using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// The screenshot and mention part of the Constellation graph (doc 19, Screenshot and mention relations [PROPOSED]). Both are read
/// from <c>entry_ref</c>: a <c>blob</c> reference whose frozen snapshot has an <c>image/*</c> <c>mediaType</c> becomes a
/// <c>screenshot</c> node keyed by the blob hash, with a <c>parent</c> edge to each GC it is attached to; a <c>pr</c>, <c>task</c>,
/// <c>vault_doc</c> or <c>gc</c> reference becomes a <c>mentions</c> edge from the GC to that node. A GC is visible to its current
/// members and the owner only, and the merge drops an edge whose other end the viewer cannot see. No message body is read.
/// </summary>
public sealed class GcReferenceGraphContributor(NpgsqlDataSource dataSource) : IConstellationGraphContributor
{
    private const string _sql = """
        SELECT DISTINCT r.gc_id, r.ref_kind, r.ref_id, COALESCE(r.media_type, r.snapshot ->> 'mediaType')
        FROM entry_ref r
        JOIN gc g ON g.gc_id = r.gc_id
        WHERE g.type_key <> 'thinking'
          AND r.ref_kind IN ('blob', 'pr', 'task', 'vault_doc', 'gc')
          AND ($1 OR r.gc_id IN (SELECT m.gc_id FROM gc_member_current m WHERE m.principal_id = $2 AND m.left_seq IS NULL))
        ORDER BY r.gc_id, r.ref_kind, r.ref_id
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

        await using var command = dataSource.CreateCommand(_sql);
        command.Parameters.AddWithValue(viewer.IsOwner);
        command.Parameters.AddWithValue(hasPrincipal ? principal : Guid.Empty);

        var rows = new List<(Guid GcId, string Kind, string RefId, string? MediaType)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(3)));
            }
        }

        return Build(rows);
    }

    /// <summary>Builds the nodes and edges from the visible reference rows. Pure, so it is tested without a database.</summary>
    public static GraphContribution Build(IEnumerable<(Guid GcId, string Kind, string RefId, string? MediaType)> rows)
    {
        var nodes = new Dictionary<string, GraphNode>(StringComparer.Ordinal);
        var edges = new HashSet<GraphEdge>();
        foreach (var (gcId, kind, refId, mediaType) in rows)
        {
            var gc = gcId.ToString("D");
            switch (kind)
            {
                case "blob":
                    if (mediaType is { } type && type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    {
                        nodes.TryAdd(refId, new GraphNode(refId, GraphNodeKind.Screenshot, ShortLabel(refId)));
                        edges.Add(new GraphEdge(refId, gc, GraphEdgeKind.Parent));
                    }

                    break;
                case "pr":
                case "task":
                case "vault_doc":
                case "gc":
                    edges.Add(new GraphEdge(gc, refId, GraphEdgeKind.Mentions));
                    break;
                default:
                    break;
            }
        }

        return new GraphContribution(nodes.Values.ToArray(), edges.ToArray());
    }

    private static string ShortLabel(string hash) => hash.Length <= 12 ? hash : hash[..12];
}
