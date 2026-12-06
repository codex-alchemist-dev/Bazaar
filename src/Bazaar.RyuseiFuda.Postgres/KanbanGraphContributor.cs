using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// Kanban's part of the Constellation graph (doc 19, Data and interfaces; doc 12): a <c>task</c> node per card, a <c>depends_on</c>
/// edge from a blocked card to the card that blocks it, and, for each pull request linked to a card, a <c>pr</c> node and an
/// <c>implements</c> edge from the PR to the card. A task is visible to members of its origin GC and to the owner; its PRs are
/// visible with it.
/// </summary>
public sealed class KanbanGraphContributor(NpgsqlDataSource dataSource) : IConstellationGraphContributor
{
    private const string _visibleTasks = """
        FROM tasks t
        WHERE $1 OR t.origin_gc_id IN (SELECT m.gc_id FROM gc_member_current m WHERE m.principal_id = $2 AND m.left_seq IS NULL)
        """;

    private const string _tasksSql = "SELECT t.id, t.title " + _visibleTasks + " ORDER BY t.id";

    private const string _blocksSql = """
        SELECT e.blocked_id, e.blocker_id FROM task_edges e
        WHERE e.blocked_id IN (SELECT t.id 
        """ + _visibleTasks + """
        )
        """;

    private const string _prLinksSql = """
        SELECT l.task_id, l.ref FROM task_links l
        WHERE l.kind = 'pr' AND l.task_id IN (SELECT t.id 
        """ + _visibleTasks + """
        )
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

        var nodes = new List<GraphNode>();
        var edges = new List<GraphEdge>();

        foreach (var (id, title) in await ReadAsync(_tasksSql, viewer, principal, r => (r.GetGuid(0), r.GetString(1)), cancellationToken).ConfigureAwait(false))
        {
            nodes.Add(new GraphNode(id.ToString("D"), GraphNodeKind.Task, title));
        }

        // A card depends on the cards that block it. The merge drops an edge whose blocker the viewer cannot see.
        foreach (var (blocked, blocker) in await ReadAsync(_blocksSql, viewer, principal, r => (r.GetGuid(0), r.GetGuid(1)), cancellationToken).ConfigureAwait(false))
        {
            edges.Add(new GraphEdge(blocked.ToString("D"), blocker.ToString("D"), GraphEdgeKind.DependsOn));
        }

        foreach (var (task, pr) in await ReadAsync(_prLinksSql, viewer, principal, r => (r.GetGuid(0), r.GetString(1)), cancellationToken).ConfigureAwait(false))
        {
            nodes.Add(new GraphNode(pr, GraphNodeKind.Pr, pr));
            edges.Add(new GraphEdge(pr, task.ToString("D"), GraphEdgeKind.Implements));
        }

        return new GraphContribution(nodes, edges);
    }

    private async Task<List<T>> ReadAsync<T>(string sql, GraphViewer viewer, Guid principal, Func<NpgsqlDataReader, T> map, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue(viewer.IsOwner);
        command.Parameters.AddWithValue(principal);
        var rows = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(map(reader));
        }

        return rows;
    }
}
