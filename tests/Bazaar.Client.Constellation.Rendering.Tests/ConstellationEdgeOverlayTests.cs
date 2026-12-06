using System.Runtime.InteropServices;

namespace Bazaar.Constellation.Rendering.Tests;

public class ConstellationEdgeOverlayTests
{
    [Fact]
    public void Each_edge_is_one_link_line_of_six_vertices_in_the_link_colour()
    {
        var scene = new ConstellationScene(3, new[] { 0, 1, 1, 2 }, ReadOnlyMemory<int>.Empty);
        var canvas = new OverlayCanvas { WorldPerPixel = 0.01f };

        new ConstellationEdgeOverlay(scene).Plan([0f, 0f, 1f, 0f, 2f, 0f], 2, canvas);

        Assert.Equal(2 * 6, canvas.VertexCount);
        Assert.All(Vertices(canvas), vertex => Assert.Equal(ConstellationEdgeOverlay.LinkColour, vertex.Colour));
    }

    [Fact]
    public void An_edge_to_a_node_outside_the_sampled_positions_is_skipped()
    {
        var scene = new ConstellationScene(3, new[] { 0, 1, 1, 2 }, ReadOnlyMemory<int>.Empty);
        var canvas = new OverlayCanvas();

        // Only two nodes are sampled, so the edge 1-2 is skipped and the edge 0-1 is kept.
        new ConstellationEdgeOverlay(scene).Plan([0f, 0f, 1f, 0f], 2, canvas);

        Assert.Equal(6, canvas.VertexCount);
    }

    [Fact]
    public void Positions_with_fewer_than_two_dimensions_draw_nothing()
    {
        var scene = new ConstellationScene(2, new[] { 0, 1 }, ReadOnlyMemory<int>.Empty);
        var canvas = new OverlayCanvas();

        new ConstellationEdgeOverlay(scene).Plan([0f, 1f], 1, canvas);

        Assert.Equal(0, canvas.VertexCount);
    }

    [Fact]
    public void A_scene_without_edges_draws_nothing()
    {
        var scene = new ConstellationScene(2, ReadOnlyMemory<int>.Empty, ReadOnlyMemory<int>.Empty);
        var canvas = new OverlayCanvas();

        new ConstellationEdgeOverlay(scene).Plan([0f, 0f, 1f, 1f], 2, canvas);

        Assert.Equal(0, canvas.VertexCount);
    }

    private readonly record struct Vertex(OverlayColour Colour);

    private static List<Vertex> Vertices(OverlayCanvas canvas)
    {
        var floats = MemoryMarshal.Cast<byte, float>(canvas.Bytes);
        var result = new List<Vertex>();
        for (int index = 0; index < floats.Length; index += OverlayCanvas.FloatsPerVertex)
        {
            result.Add(new Vertex(new OverlayColour(floats[index + 4], floats[index + 5], floats[index + 6], floats[index + 7])));
        }

        return result;
    }
}
