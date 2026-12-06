using Bazaar.Contracts.Graph;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// Reads the viewer's projection from <see cref="IConstellationGraphSource"/> (the same call the tile route makes, so version and
/// visibility agree) and applies the operator's node cap: above it only the counts are returned (doc 19, "Limits").
/// </summary>
public sealed class ConstellationGraphReadHandler(IConstellationGraphSource source, int nodeCap) : IConstellationGraphReadHandler
{
    private readonly IConstellationGraphSource _source = source ?? throw new ArgumentNullException(nameof(source));
    private readonly int _nodeCap = nodeCap > 0
        ? nodeCap
        : throw new ArgumentOutOfRangeException(nameof(nodeCap), nodeCap, "The node cap must be positive.");

    public async Task<ConstellationGraphRead> ReadAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var snapshot = await _source.GetSnapshotAsync(viewer, cancellationToken).ConfigureAwait(false);
        return snapshot.Nodes.Count > _nodeCap
            ? new ConstellationGraphRead(snapshot.GraphVersion, true, snapshot.Nodes.Count, [], [])
            : new ConstellationGraphRead(snapshot.GraphVersion, false, snapshot.Nodes.Count, snapshot.Nodes, snapshot.Edges);
    }
}
