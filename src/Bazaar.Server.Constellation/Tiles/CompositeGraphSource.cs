using System.Text;
using Bazaar.Contracts.Graph;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// The graph the Constellation lays out: a base source (the Vault, doc 18) merged with whatever each registered
/// <see cref="IConstellationGraphContributor"/> adds (gc, task, pr, commit, branch and screenshot nodes, doc 19). With no
/// contributors the result is the base graph unchanged.
/// </summary>
/// <remarks>
/// The merge is deterministic: nodes sort by id (a node a contributor repeats keeps the first kind seen, with the base graph first),
/// edges sort by source, target and kind, duplicates collapse, and an edge with a missing end or a self-link is dropped. The version
/// hashes node ids and kinds and edge ends and kinds. A contributor that throws is skipped for that call so one broken source cannot
/// blank the graph; the base graph and the other sources still show.
/// </remarks>
public sealed class CompositeGraphSource(IConstellationGraphSource baseSource, IEnumerable<IConstellationGraphContributor> contributors) : IConstellationGraphSource
{
    private readonly IConstellationGraphSource _base = baseSource ?? throw new ArgumentNullException(nameof(baseSource));
    private readonly IConstellationGraphContributor[] _contributors = (contributors ?? throw new ArgumentNullException(nameof(contributors))).ToArray();

    /// <inheritdoc />
    public Task<GraphSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        GetSnapshotAsync(GraphViewer.Owner, cancellationToken);

    /// <inheritdoc />
    public async Task<GraphSnapshot> GetSnapshotAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var snapshot = await _base.GetSnapshotAsync(viewer, cancellationToken).ConfigureAwait(false);
        if (_contributors.Length == 0)
        {
            return snapshot;
        }

        var parts = new List<GraphContribution>(_contributors.Length);
        foreach (var contributor in _contributors)
        {
            try
            {
                parts.Add(await contributor.GetContributionAsync(viewer, cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // A failing source adds nothing this time.
            }
        }

        return Merge(snapshot, parts);
    }

    /// <summary>Merges a base snapshot with contributions. Pure, so it is tested without a host.</summary>
    public static GraphSnapshot Merge(GraphSnapshot baseSnapshot, IReadOnlyList<GraphContribution> contributions)
    {
        ArgumentNullException.ThrowIfNull(baseSnapshot);
        ArgumentNullException.ThrowIfNull(contributions);

        var kinds = new Dictionary<string, GraphNodeKind>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in baseSnapshot.Nodes.Concat(contributions.SelectMany(c => c.Nodes)))
        {
            kinds.TryAdd(node.Id, node.Kind);
            // The first non-empty title wins, in the order the sources were added, so a node's label does not flip between reads.
            if (!string.IsNullOrWhiteSpace(node.Label))
            {
                labels.TryAdd(node.Id, node.Label);
            }
        }

        var edges = baseSnapshot.Edges.Concat(contributions.SelectMany(c => c.Edges))
            .Where(e => e.From != e.To && kinds.ContainsKey(e.From) && kinds.ContainsKey(e.To))
            .Distinct()
            .OrderBy(e => e.From, StringComparer.Ordinal)
            .ThenBy(e => e.To, StringComparer.Ordinal)
            .ThenBy(e => e.Kind)
            .ToArray();
        var nodes = kinds.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new GraphNode(k.Key, k.Value, labels.GetValueOrDefault(k.Key))).ToArray();
        return new GraphSnapshot(VersionOf(nodes, edges), nodes, edges);
    }

    private static long VersionOf(GraphNode[] nodes, GraphEdge[] edges)
    {
        var hash = 14695981039346656037UL;
        foreach (var node in nodes)
        {
            hash = Fold(hash, $"n {node.Id} {(int)node.Kind} {node.Label}\n");
        }

        foreach (var edge in edges)
        {
            hash = Fold(hash, $"e {edge.From} {edge.To} {(int)edge.Kind}\n");
        }

        return (long)(hash & 0x7FFF_FFFF_FFFF_FFFFUL);
    }

    private static ulong Fold(ulong hash, string text)
    {
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }

        return hash;
    }
}
