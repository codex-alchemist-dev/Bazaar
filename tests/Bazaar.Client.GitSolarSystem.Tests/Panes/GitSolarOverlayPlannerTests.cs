using System.Runtime.InteropServices;
using Bazaar.Client.GitSolarSystem.Panes;
using Bazaar.Constellation.Rendering;

namespace Bazaar.Client.GitSolarSystem.Tests.Panes;

public class GitSolarOverlayPlannerTests
{
    // Node order follows the snapshot: 0 = merge (main), 1 = feature (agent/solar), 2 = base (main).
    // Main's commits sit at x = 2 and 0, so the core is (1, 0): the main ring has radius 1 and the feature ring radius 3.
    private static readonly float[] _positions = [2f, 0f, 0f, 4f, 0f, 0f, 0f, 0f, 0f];

    private static GitSolarScene Scene() => GitSolarSceneBuilder.Build(GitSolarFixtures.Snapshot());

    private static OverlayCanvas Plan(string? selectedSha = null, bool stale = false, float worldPerPixel = 0.001f)
    {
        var canvas = new OverlayCanvas { WorldPerPixel = worldPerPixel };
        new GitSolarOverlayPlanner(Scene(), selectedSha, stale).Plan(_positions, 3, canvas);
        return canvas;
    }

    [Fact]
    public void Each_branch_draws_an_orbit_ring_and_each_edge_a_line_or_comet_dashes_with_an_arrow()
    {
        OverlayCanvas canvas = Plan();

        // Two orbit rings of 96 segments (6 vertices each); one solid parent edge (a quad); the comet from feature to merge is
        // 2 world units long, dashed every 7 px at 0.001 world per px: ceil(2 / 0.007) = 286 dashes; one arrowhead (3 vertices).
        const int ringVertices = 2 * 96 * 6;
        const int solidEdgeVertices = 6;
        const int cometDashVertices = 286 * 6;
        const int arrowVertices = 3;
        Assert.Equal(ringVertices + solidEdgeVertices + cometDashVertices + arrowVertices, canvas.VertexCount);
    }

    [Fact]
    public void The_comet_edge_is_drawn_in_the_comet_colour_and_the_parent_edge_in_the_edge_colour()
    {
        OverlayCanvas canvas = Plan();

        var colours = Colours(canvas);
        Assert.Contains(GitSolarOverlayPlanner.CometColour, colours);
        Assert.Contains(GitSolarOverlayPlanner.EdgeColour, colours);
        Assert.Contains(GitSolarOverlayPlanner.RingColour, colours);
    }

    [Fact]
    public void A_selected_commit_adds_a_selection_ring_of_96_segments()
    {
        int without = Plan().VertexCount;

        int with = Plan(GitSolarFixtures.FeatureSha).VertexCount;

        Assert.Equal(96 * 6, with - without);
    }

    [Fact]
    public void An_unknown_selection_adds_nothing()
    {
        Assert.Equal(Plan().VertexCount, Plan("0000000000000000").VertexCount);
    }

    [Fact]
    public void A_stale_view_ends_with_a_clip_space_tint()
    {
        OverlayCanvas canvas = Plan(stale: true);

        var vertices = Vertices(canvas);
        Assert.All(vertices.TakeLast(6), vertex => Assert.Equal(1f, vertex.Space));
        Assert.Equal(GitSolarOverlayPlanner.StaleColour, vertices[^1].Colour);
    }

    [Fact]
    public void A_fresh_view_has_no_tint()
    {
        Assert.DoesNotContain(Vertices(Plan()), vertex => vertex.Space > 0.5f);
    }

    [Fact]
    public void Empty_positions_draw_nothing()
    {
        var canvas = new OverlayCanvas();

        new GitSolarOverlayPlanner(Scene(), GitSolarFixtures.MergeSha, stale: false).Plan(ReadOnlySpan<float>.Empty, 3, canvas);

        Assert.Equal(0, canvas.VertexCount);
    }

    [Fact]
    public void Dimensions_below_two_draw_nothing()
    {
        var canvas = new OverlayCanvas();

        new GitSolarOverlayPlanner(Scene(), null, stale: false).Plan(_positions, 1, canvas);

        Assert.Equal(0, canvas.VertexCount);
    }

    private static HashSet<OverlayColour> Colours(OverlayCanvas canvas) =>
        Vertices(canvas).Select(vertex => vertex.Colour).ToHashSet();

    private readonly record struct Vertex(float X, float Y, float Space, OverlayColour Colour);

    private static List<Vertex> Vertices(OverlayCanvas canvas)
    {
        var floats = MemoryMarshal.Cast<byte, float>(canvas.Bytes);
        var result = new List<Vertex>();
        for (int index = 0; index < floats.Length; index += OverlayCanvas.FloatsPerVertex)
        {
            var colour = new OverlayColour(floats[index + 4], floats[index + 5], floats[index + 6], floats[index + 7]);
            result.Add(new Vertex(floats[index], floats[index + 1], floats[index + 2], colour));
        }

        return result;
    }
}
