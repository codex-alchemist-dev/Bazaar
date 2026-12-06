namespace Bazaar.Constellation.Rendering;

/// <summary>
/// Plans the link lines of a Constellation scene for the overlay pass: one thin line per edge pair, drawn between the sampled
/// node positions in a low-alpha night-sky colour so the links sit under the nodes. Pure: it fills an <see cref="OverlayCanvas"/>
/// and builds no device objects. Edges whose endpoints fall outside the sampled positions are skipped.
/// </summary>
public sealed class ConstellationEdgeOverlay
{
    /// <summary>Link line width in screen pixels.</summary>
    public const float LinkWidthPixels = 1f;

    /// <summary>Link colour (RGBA): a cool grey-blue at 40 % alpha on the black ground.</summary>
    public static readonly OverlayColour LinkColour = new(0.55f, 0.62f, 0.80f, 0.40f);

    private readonly ReadOnlyMemory<int> _edgePairs;
    private readonly int _nodeCount;

    /// <param name="scene">The scene whose edges are drawn.</param>
    public ConstellationEdgeOverlay(ConstellationScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _edgePairs = scene.EdgePairs;
        _nodeCount = scene.NodeCount;
    }

    /// <summary>
    /// Fills the canvas with one line per edge. Positions are packed with <paramref name="dimensions"/> floats per node (x and y
    /// first), as the renderer samples them. Nothing is drawn when the positions are too short for the scene.
    /// </summary>
    public void Plan(ReadOnlySpan<float> positions, int dimensions, OverlayCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (dimensions < 2)
        {
            return;
        }

        int nodes = Math.Min(_nodeCount, positions.Length / dimensions);
        ReadOnlySpan<int> pairs = _edgePairs.Span;
        for (int edge = 0; edge + 1 < pairs.Length; edge += 2)
        {
            int from = pairs[edge];
            int to = pairs[edge + 1];
            if (from < 0 || to < 0 || from >= nodes || to >= nodes)
            {
                continue;
            }

            canvas.AddLine(
                positions[from * dimensions],
                positions[(from * dimensions) + 1],
                positions[to * dimensions],
                positions[(to * dimensions) + 1],
                LinkWidthPixels,
                LinkColour);
        }
    }
}
