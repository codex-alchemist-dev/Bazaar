using Bazaar.CodeGraph;
using Bazaar.Server.Constellation.GraphRetrieval;

namespace Bazaar.Server.CodeGraph;

/// <summary>
/// Blast radius over a project's file graph (docs/design/code-project-graph.md, Blast radius): a cycle-safe closure of
/// <see cref="GraphEdgeKind.References"/> edges on the Constellation graph kernel (doc 64; CPU engine).
/// </summary>
public sealed class BlastRadiusService(ICodeGraphProvider graphs, IGraphKernel? kernel, CodeGraphSettings settings) : IBlastRadiusService
{
    /// <inheritdoc />
    public async Task<BlastRadiusResult?> QueryAsync(BlastRadiusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (kernel is null)
        {
            throw new CodeGraphUnavailableException("NoGraphKernel");
        }

        var graph = await graphs.GetAsync(request.Project, cancellationToken).ConfigureAwait(false);
        if (graph is null)
        {
            return null;
        }

        var ids = graph.Files.Select(f => f.Path).ToArray();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Length; i++)
        {
            index[ids[i]] = i;
        }

        var confidenceOf = new Dictionary<(int, int), CodeReferenceConfidence>();
        var rows = new List<(int From, int To)>();
        foreach (var r in graph.References)
        {
            if (index.TryGetValue(r.From, out var from) && index.TryGetValue(r.To, out var to))
            {
                rows.Add((from, to));
                confidenceOf[(from, to)] = r.Confidence;
            }
        }

        rows.Sort();
        var offsets = new int[ids.Length + 1];
        foreach (var (from, _) in rows)
        {
            offsets[from + 1]++;
        }

        for (var i = 0; i < ids.Length; i++)
        {
            offsets[i + 1] += offsets[i];
        }

        var snapshot = new GraphSnapshot(
            ids,
            offsets,
            rows.Select(r => r.To).ToArray(),
            rows.Select(_ => (byte)GraphEdgeKind.References).ToArray(),
            rows.Select(_ => (float)GraphEdgeWeights.Default(GraphEdgeKind.References)).ToArray());

        var unknown = new List<string>();
        var rootIndexes = new SortedSet<int>();
        foreach (var file in request.Files.Distinct(StringComparer.Ordinal))
        {
            if (index.TryGetValue(file, out var i))
            {
                rootIndexes.Add(i);
            }
            else
            {
                unknown.Add(file);
            }
        }

        var maxNodes = Math.Clamp(request.MaxNodes, 1, settings.MaxBlastNodes);
        var maxDepth = Math.Clamp(request.MaxDepth, 1, 10);
        var affected = new Dictionary<int, AffectedFile>();
        var cycles = new SortedSet<string>(StringComparer.Ordinal);
        var truncated = false;
        var roots = rootIndexes.ToArray();

        if (roots.Length > 0)
        {
            foreach (var (direction, edge) in Directions(request.Direction))
            {
                // One extra level reveals whether the depth cap cut anything; one extra node whether the node cap did.
                var result = await kernel.TryClosureAsync(new ClosureRequest
                {
                    Snapshot = snapshot,
                    Roots = roots,
                    Direction = edge,
                    Kinds = EdgeKindSet.Of(GraphEdgeKind.References),
                    MaxDepth = maxDepth + 1,
                    MaxNodes = roots.Length + maxNodes + 1,
                }, cancellationToken).ConfigureAwait(false);
                if (!result.Succeeded)
                {
                    throw new CodeGraphUnavailableException(result.Reason.ToString());
                }

                var value = result.Value!;
                var worst = new Dictionary<int, CodeReferenceConfidence>();
                var admitted = 0;
                foreach (var node in value.Nodes)
                {
                    if (node.Depth == 0)
                    {
                        continue;
                    }

                    if (node.Depth > maxDepth || admitted >= maxNodes)
                    {
                        truncated = true;
                        continue;
                    }

                    var step = edge == EdgeDirection.Incoming ? (node.Node, node.Predecessor) : (node.Predecessor, node.Node);
                    var stepConfidence = confidenceOf.GetValueOrDefault(step);
                    var path = worst.TryGetValue(node.Predecessor, out var up) && up > stepConfidence ? up : stepConfidence;
                    worst[node.Node] = path;
                    admitted++;
                    if (!affected.TryGetValue(node.Node, out var existing) || node.Depth < existing.Depth)
                    {
                        affected[node.Node] = new AffectedFile(ids[node.Node], node.Depth, ids[node.Predecessor], direction, path);
                    }
                }

                foreach (var c in value.CycleNodes)
                {
                    cycles.Add(ids[c]);
                }
            }
        }

        var list = affected.Values.Where(a => !rootIndexes.Contains(index[a.Path])).OrderBy(a => a.Depth).ThenBy(a => a.Path, StringComparer.Ordinal).ToList();
        if (list.Count > maxNodes)
        {
            list.RemoveRange(maxNodes, list.Count - maxNodes);
            truncated = true;
        }

        return new BlastRadiusResult(
            [.. rootIndexes.Select(i => ids[i])],
            list,
            unknown,
            [.. cycles.Where(c => list.Any(a => a.Path == c) || rootIndexes.Contains(index[c]))],
            truncated,
            ids.Length,
            rows.Count);
    }

    private static IEnumerable<(BlastDirection, EdgeDirection)> Directions(BlastDirection direction)
    {
        if (direction is BlastDirection.Dependents or BlastDirection.Both)
        {
            yield return (BlastDirection.Dependents, EdgeDirection.Incoming);
        }

        if (direction is BlastDirection.Dependencies or BlastDirection.Both)
        {
            yield return (BlastDirection.Dependencies, EdgeDirection.Outgoing);
        }
    }
}
