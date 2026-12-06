using System.Runtime.InteropServices;

namespace Bazaar.Constellation.Rendering.Tests;

public class OverlayCanvasTests
{
    [Fact]
    public void A_line_is_two_triangles_as_wide_as_its_pixel_width()
    {
        var canvas = new OverlayCanvas { WorldPerPixel = 0.5f };

        canvas.AddLine(0f, 0f, 1f, 0f, 2f, new OverlayColour(1f, 0f, 0f, 1f));

        // Width 2 px at 0.5 world per pixel: the quad spans y from -0.5 to 0.5.
        Assert.Equal(6, canvas.VertexCount);
        foreach (var vertex in Vertices(canvas))
        {
            Assert.Contains(vertex.X, new[] { 0f, 1f });
            Assert.Contains(vertex.Y, new[] { -0.5f, 0.5f });
            Assert.Equal(0f, vertex.Space);
        }
    }

    [Fact]
    public void A_dashed_line_is_one_quad_per_dash()
    {
        var canvas = new OverlayCanvas { WorldPerPixel = 1f };

        // Dashes of 2 and gaps of 2 along length 10: starts at 0, 4 and 8, the last dash clipped to the end.
        canvas.AddDashedLine(0f, 0f, 10f, 0f, 1f, 2f, 2f, new OverlayColour(1f, 1f, 1f, 1f));

        Assert.Equal(3 * 6, canvas.VertexCount);
    }

    [Fact]
    public void A_ring_is_one_quad_per_segment()
    {
        var canvas = new OverlayCanvas { WorldPerPixel = 0.1f };

        canvas.AddRing(0f, 0f, 1f, 1f, new OverlayColour(1f, 1f, 1f, 1f), segments: 8);

        Assert.Equal(8 * 6, canvas.VertexCount);
    }

    [Fact]
    public void An_arrowhead_is_one_triangle_with_its_tip_on_the_point_and_its_base_behind_it()
    {
        var canvas = new OverlayCanvas { WorldPerPixel = 1f };

        canvas.AddArrowhead(1f, 0f, 1f, 0f, 2f, 1f, new OverlayColour(1f, 1f, 1f, 1f));

        var vertices = Vertices(canvas);
        Assert.Equal(3, vertices.Count);
        Assert.Equal((1f, 0f), (vertices[0].X, vertices[0].Y));
        Assert.Equal(-1f, vertices[1].X);
        Assert.Equal(-1f, vertices[2].X);
        Assert.Equal(1f, MathF.Abs(vertices[1].Y));
        Assert.Equal(-vertices[1].Y, vertices[2].Y);
    }

    [Fact]
    public void A_tint_covers_the_whole_surface_in_clip_space()
    {
        var canvas = new OverlayCanvas();

        canvas.AddTint(new OverlayColour(0.5f, 0.5f, 0.5f, 0.25f));

        var vertices = Vertices(canvas);
        Assert.Equal(6, vertices.Count);
        Assert.All(vertices, vertex => Assert.Equal(1f, vertex.Space));
        Assert.All(vertices, vertex => Assert.InRange(vertex.X, -1f, 1f));
        Assert.All(vertices, vertex => Assert.InRange(vertex.Y, -1f, 1f));
    }

    [Fact]
    public void Bytes_hold_32_bytes_per_vertex_with_the_colour_at_offset_16()
    {
        var canvas = new OverlayCanvas();

        canvas.AddTint(new OverlayColour(0.1f, 0.2f, 0.3f, 0.4f));

        Assert.Equal(6 * OverlayCanvas.VertexStride, canvas.Bytes.Length);
        Assert.Equal(32, OverlayCanvas.VertexStride);
        var floats = MemoryMarshal.Cast<byte, float>(canvas.Bytes);
        Assert.Equal(0.1f, floats[OverlayCanvas.ColourOffset / sizeof(float)]);
        Assert.Equal(0.4f, floats[(OverlayCanvas.ColourOffset / sizeof(float)) + 3]);
    }

    [Fact]
    public void Non_finite_or_empty_input_adds_nothing()
    {
        var canvas = new OverlayCanvas();
        var colour = new OverlayColour(1f, 1f, 1f, 1f);

        canvas.AddLine(float.NaN, 0f, 1f, 0f, 1f, colour);
        canvas.AddLine(0f, 0f, 0f, 0f, 1f, colour);
        canvas.AddRing(0f, 0f, 0f, 1f, colour);
        canvas.AddDashedLine(0f, 0f, 1f, 0f, 1f, 0f, 1f, colour);

        Assert.Equal(0, canvas.VertexCount);
        Assert.True(canvas.Bytes.IsEmpty);
    }

    [Fact]
    public void Clear_forgets_the_primitives_but_keeps_the_canvas_usable()
    {
        var canvas = new OverlayCanvas();
        canvas.AddTint(new OverlayColour(1f, 1f, 1f, 1f));

        canvas.Clear();
        canvas.AddTint(new OverlayColour(1f, 1f, 1f, 1f));

        Assert.Equal(6, canvas.VertexCount);
    }

    private readonly record struct Vertex(float X, float Y, float Space);

    private static List<Vertex> Vertices(OverlayCanvas canvas)
    {
        var floats = MemoryMarshal.Cast<byte, float>(canvas.Bytes);
        var result = new List<Vertex>();
        for (int index = 0; index < floats.Length; index += OverlayCanvas.FloatsPerVertex)
        {
            result.Add(new Vertex(floats[index], floats[index + 1], floats[index + 2]));
        }

        return result;
    }
}
