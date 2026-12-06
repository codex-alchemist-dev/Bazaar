using Bazaar.Constellation.Rendering;

namespace Bazaar.Client.GitSolarSystem.Panes;

/// <summary>
/// Plans the Git Solar System overlay (doc 19; owner 2026-12-06: Vulkan only, no Skia): one orbit ring per branch about the
/// default-branch core, parent edges as thin lines, merged-branch comets as thicker dashed lines with an arrowhead at the merge
/// commit, a white selection ring around the selected commit, and a grey tint while the view is stale. Pure: it fills an
/// <see cref="OverlayCanvas"/> from the sampled positions, so it is testable without a GPU. The renderer draws the result.
/// </summary>
public sealed class GitSolarOverlayPlanner
{
    /// <summary>The node radius in world units, matching the renderer's default node style. The selection ring sits outside it.</summary>
    public const float NodeRadiusWorld = 0.012f;

    /// <summary>Gap in pixels between the node body and the selection ring.</summary>
    public const float SelectionGapPixels = 3f;

    /// <summary>Width in pixels of the selection ring.</summary>
    public const float SelectionWidthPixels = 2f;

    /// <summary>Width in pixels of a parent edge.</summary>
    public const float EdgeWidthPixels = 1f;

    /// <summary>Width in pixels of an orbit ring.</summary>
    public const float RingWidthPixels = 1f;

    /// <summary>Width in pixels of a comet edge.</summary>
    public const float CometWidthPixels = 2.5f;

    /// <summary>Dash and gap lengths in pixels for a comet edge.</summary>
    public const float CometDashPixels = 4f;

    /// <summary>Gap in pixels between comet dashes.</summary>
    public const float CometGapPixels = 3f;

    /// <summary>Length in pixels of a comet's arrowhead, and its half width.</summary>
    public const float ArrowLengthPixels = 10f;

    /// <summary>Half width in pixels of a comet's arrowhead.</summary>
    public const float ArrowHalfWidthPixels = 4f;

    /// <summary>Orbit ring colour (RGBA).</summary>
    public static readonly OverlayColour RingColour = new(160f / 255f, 170f / 255f, 190f / 255f, 70f / 255f);

    /// <summary>Parent edge colour (RGBA).</summary>
    public static readonly OverlayColour EdgeColour = new(150f / 255f, 150f / 255f, 150f / 255f, 120f / 255f);

    /// <summary>Comet edge and arrowhead colour (RGBA).</summary>
    public static readonly OverlayColour CometColour = new(240f / 255f, 180f / 255f, 60f / 255f, 220f / 255f);

    /// <summary>Selection ring colour (RGBA).</summary>
    public static readonly OverlayColour SelectionColour = new(1f, 1f, 1f, 1f);

    /// <summary>Stale tint colour (RGBA).</summary>
    public static readonly OverlayColour StaleColour = new(120f / 255f, 120f / 255f, 120f / 255f, 90f / 255f);

    private readonly GitSolarScene _scene;
    private readonly int[] _branchOfNode;
    private readonly int _selectedIndex;
    private readonly bool _stale;
    private float[] _xy = [];

    /// <param name="scene">The scene whose commits, branches and edges are drawn.</param>
    /// <param name="selectedSha">The selected commit's sha, or null for none.</param>
    /// <param name="stale">True while the view shows the stale tint.</param>
    public GitSolarOverlayPlanner(GitSolarScene scene, string? selectedSha, bool stale)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _scene = scene;
        _stale = stale;
        _branchOfNode = scene.BranchOfNode.ToArray();
        _selectedIndex = IndexOf(scene.Shas, selectedSha);
    }

    /// <summary>
    /// Fills the canvas with the overlay for one frame. The positions are packed with <paramref name="dimensions"/> floats per
    /// node (x and y first), as the renderer samples them. Nothing is drawn when the positions do not match the scene.
    /// </summary>
    public void Plan(ReadOnlySpan<float> positions, int dimensions, OverlayCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (dimensions < 2)
        {
            return;
        }

        int nodes = Math.Min(_scene.Shas.Count, positions.Length / dimensions);
        if (_xy.Length != 2 * nodes)
        {
            _xy = new float[2 * nodes];
        }

        for (int node = 0; node < nodes; node++)
        {
            _xy[2 * node] = positions[node * dimensions];
            _xy[(2 * node) + 1] = positions[(node * dimensions) + 1];
        }

        ReadOnlySpan<float> xy = _xy;
        ReadOnlySpan<int> branches = _branchOfNode;
        (float centreX, float centreY) = GitSolarGeometry.CoreCentre(xy, branches);
        for (int branch = 0; branch < _scene.BranchNames.Count; branch++)
        {
            float radius = GitSolarGeometry.RingRadius(xy, branches, branch, centreX, centreY);
            if (radius > 0f)
            {
                canvas.AddRing(centreX, centreY, radius, RingWidthPixels, RingColour);
            }
        }

        PlanEdges(nodes, canvas);

        if (_selectedIndex >= 0 && _selectedIndex < nodes)
        {
            float x = _xy[2 * _selectedIndex];
            float y = _xy[(2 * _selectedIndex) + 1];
            float radius = NodeRadiusWorld + (SelectionGapPixels * canvas.WorldPerPixel);
            canvas.AddRing(x, y, radius, SelectionWidthPixels, SelectionColour);
        }

        if (_stale)
        {
            canvas.AddTint(StaleColour);
        }
    }

    private void PlanEdges(int nodes, OverlayCanvas canvas)
    {
        ReadOnlySpan<int> pairs = _scene.Scene.EdgePairs.Span;
        int edgeCount = pairs.Length / 2;
        for (int edge = 0; edge < edgeCount; edge++)
        {
            int from = pairs[2 * edge];
            int to = pairs[(2 * edge) + 1];
            if (from < 0 || to < 0 || from >= nodes || to >= nodes)
            {
                continue;
            }

            float x0 = _xy[2 * from];
            float y0 = _xy[(2 * from) + 1];
            float x1 = _xy[2 * to];
            float y1 = _xy[(2 * to) + 1];
            if (!_scene.CometEdges.Contains(edge))
            {
                canvas.AddLine(x0, y0, x1, y1, EdgeWidthPixels, EdgeColour);
                continue;
            }

            canvas.AddDashedLine(x0, y0, x1, y1, CometWidthPixels, CometDashPixels, CometGapPixels, CometColour);
            PlanArrowhead(x0, y0, x1, y1, canvas);
        }
    }

    /// <summary>The comet arrow points at the merge commit (the edge's target), stopped short of the node body.</summary>
    private static void PlanArrowhead(float x0, float y0, float x1, float y1, OverlayCanvas canvas)
    {
        float dx = x1 - x0;
        float dy = y1 - y0;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        float arrowWorld = ArrowLengthPixels * canvas.WorldPerPixel;
        if (!(length > 2f * arrowWorld))
        {
            return;
        }

        float ux = dx / length;
        float uy = dy / length;
        float tipX = x1 - (ux * NodeRadiusWorld);
        float tipY = y1 - (uy * NodeRadiusWorld);
        canvas.AddArrowhead(tipX, tipY, ux, uy, ArrowLengthPixels, ArrowHalfWidthPixels, CometColour);
    }

    private static int IndexOf(IReadOnlyList<string> shas, string? sha)
    {
        if (sha is null)
        {
            return -1;
        }

        for (int index = 0; index < shas.Count; index++)
        {
            if (string.Equals(shas[index], sha, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }
}
