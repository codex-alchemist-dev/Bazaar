using System.Runtime.InteropServices;

namespace Bazaar.Constellation.Rendering;

/// <summary>
/// An RGBA colour with each channel in 0..1 (linear, as the node styles use it).
/// </summary>
public readonly record struct OverlayColour(float R, float G, float B, float A);

/// <summary>
/// Fills an overlay canvas with the positions of one frame. The renderer calls it once per draw with the sampled node
/// positions (dimensions floats per node, x and y first) and the canvas to fill.
/// </summary>
public delegate void OverlayBuilder(ReadOnlySpan<float> positions, int dimensions, OverlayCanvas canvas);

/// <summary>
/// A renderer that can draw overlay primitives (lines, dashed lines, rings, arrowheads and tints) on top of its scene. The
/// builder runs at each draw, so the overlay follows the eased positions. Passing null removes the overlay.
/// </summary>
public interface IConstellationOverlayTarget
{
    /// <summary>Sets the builder that fills the overlay each frame. Wakes the renderer.</summary>
    void SetOverlay(OverlayBuilder? builder);
}

/// <summary>
/// Accumulates overlay primitives as triangles for the overlay pass. Widths and dash lengths are given in screen pixels and
/// converted to world units with <see cref="WorldPerPixel"/>, which the renderer sets from its current view before each build.
/// Each vertex is 8 floats (32 bytes): x, y, space, padding, r, g, b, a. Space 0 means world coordinates (the view maps them
/// to clip space); space 1 means clip coordinates already, which is how a tint covers the whole surface.
/// Builds no device objects, so the geometry can be checked without a GPU. Not thread safe.
/// </summary>
public sealed class OverlayCanvas
{
    /// <summary>Floats per vertex: position (x, y, space) and padding, then colour (r, g, b, a).</summary>
    public const int FloatsPerVertex = 8;

    /// <summary>Bytes per vertex.</summary>
    public const int VertexStride = FloatsPerVertex * sizeof(float);

    /// <summary>Byte offset of the colour within a vertex.</summary>
    public const int ColourOffset = 4 * sizeof(float);

    private const float _tau = MathF.PI * 2f;
    private float[] _floats = new float[FloatsPerVertex * 256];
    private int _length;

    /// <summary>World units per screen pixel. Set from the view before a build; 1 means widths are in world units.</summary>
    public float WorldPerPixel { get; set; } = 1f;

    /// <summary>Vertices recorded since the last <see cref="Clear"/>.</summary>
    public int VertexCount => _length / FloatsPerVertex;

    /// <summary>The recorded vertices as bytes, ready for the overlay vertex buffer.</summary>
    public ReadOnlySpan<byte> Bytes => MemoryMarshal.AsBytes(_floats.AsSpan(0, _length));

    /// <summary>Forgets every primitive, keeping the buffer for the next build.</summary>
    public void Clear() => _length = 0;

    /// <summary>A straight line segment of the given width in pixels, as two triangles.</summary>
    public void AddLine(float x0, float y0, float x1, float y1, float widthPixels, OverlayColour colour)
    {
        if (!IsFinite(x0, y0, x1, y1) || !(widthPixels > 0f))
        {
            return;
        }

        float dx = x1 - x0;
        float dy = y1 - y0;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        if (length <= 0f)
        {
            return;
        }

        float half = widthPixels * WorldPerPixel * 0.5f;
        float nx = -dy / length * half;
        float ny = dx / length * half;
        Vertex(x0 + nx, y0 + ny, colour);
        Vertex(x0 - nx, y0 - ny, colour);
        Vertex(x1 + nx, y1 + ny, colour);
        Vertex(x0 - nx, y0 - ny, colour);
        Vertex(x1 - nx, y1 - ny, colour);
        Vertex(x1 + nx, y1 + ny, colour);
    }

    /// <summary>
    /// A dashed line: dashes of <paramref name="dashPixels"/> separated by gaps of <paramref name="gapPixels"/>, both measured
    /// along the segment in screen pixels. The first dash starts at the start point.
    /// </summary>
    public void AddDashedLine(float x0, float y0, float x1, float y1, float widthPixels, float dashPixels, float gapPixels, OverlayColour colour)
    {
        if (!IsFinite(x0, y0, x1, y1) || !(dashPixels > 0f) || !(gapPixels >= 0f))
        {
            return;
        }

        float dx = x1 - x0;
        float dy = y1 - y0;
        float length = MathF.Sqrt((dx * dx) + (dy * dy));
        if (length <= 0f)
        {
            return;
        }

        float ux = dx / length;
        float uy = dy / length;
        float dash = dashPixels * WorldPerPixel;
        float period = (dashPixels + gapPixels) * WorldPerPixel;
        for (float start = 0f; start < length; start += period)
        {
            float end = MathF.Min(start + dash, length);
            AddLine(x0 + (ux * start), y0 + (uy * start), x0 + (ux * end), y0 + (uy * end), widthPixels, colour);
        }
    }

    /// <summary>A circle outline, drawn as <paramref name="segments"/> thick segments. The radius is in world units.</summary>
    public void AddRing(float centreX, float centreY, float radius, float widthPixels, OverlayColour colour, int segments = 96)
    {
        if (!IsFinite(centreX, centreY, radius) || !(radius > 0f) || segments < 3)
        {
            return;
        }

        float previousX = centreX + radius;
        float previousY = centreY;
        for (int step = 1; step <= segments; step++)
        {
            float angle = _tau * step / segments;
            float x = centreX + (MathF.Cos(angle) * radius);
            float y = centreY + (MathF.Sin(angle) * radius);
            AddLine(previousX, previousY, x, y, widthPixels, colour);
            previousX = x;
            previousY = y;
        }
    }

    /// <summary>
    /// A triangular arrowhead. The tip is at (<paramref name="tipX"/>, <paramref name="tipY"/>) and it points along the unit
    /// vector (<paramref name="directionX"/>, <paramref name="directionY"/>), so the base sits behind the tip.
    /// </summary>
    public void AddArrowhead(float tipX, float tipY, float directionX, float directionY, float lengthPixels, float halfWidthPixels, OverlayColour colour)
    {
        if (!IsFinite(tipX, tipY, directionX, directionY) || !(lengthPixels > 0f) || !(halfWidthPixels > 0f))
        {
            return;
        }

        float length = lengthPixels * WorldPerPixel;
        float half = halfWidthPixels * WorldPerPixel;
        float backX = tipX - (directionX * length);
        float backY = tipY - (directionY * length);
        float perpX = -directionY * half;
        float perpY = directionX * half;
        Vertex(tipX, tipY, colour);
        Vertex(backX + perpX, backY + perpY, colour);
        Vertex(backX - perpX, backY - perpY, colour);
    }

    /// <summary>A colour laid over the whole surface, in clip space, so it covers nodes and edges alike.</summary>
    public void AddTint(OverlayColour colour)
    {
        Tri(-1f, -1f, 1f, -1f, 1f, 1f, -1f, 1f, colour);
    }

    private void Tri(float ax, float ay, float bx, float by, float cx, float cy, float dx, float dy, OverlayColour colour)
    {
        // Full-surface quad in clip space: space flag 1, so the shader does not apply the world view.
        AddClip(ax, ay, colour);
        AddClip(bx, by, colour);
        AddClip(cx, cy, colour);
        AddClip(ax, ay, colour);
        AddClip(cx, cy, colour);
        AddClip(dx, dy, colour);
    }

    private void Vertex(float x, float y, OverlayColour colour) => Write(x, y, 0f, colour);

    private void AddClip(float x, float y, OverlayColour colour) => Write(x, y, 1f, colour);

    private void Write(float x, float y, float space, OverlayColour colour)
    {
        if (_length + FloatsPerVertex > _floats.Length)
        {
            Array.Resize(ref _floats, _floats.Length * 2);
        }

        _floats[_length] = x;
        _floats[_length + 1] = y;
        _floats[_length + 2] = space;
        _floats[_length + 3] = 0f;
        _floats[_length + 4] = colour.R;
        _floats[_length + 5] = colour.G;
        _floats[_length + 6] = colour.B;
        _floats[_length + 7] = colour.A;
        _length += FloatsPerVertex;
    }

    private static bool IsFinite(float a, float b, float c) =>
        float.IsFinite(a) && float.IsFinite(b) && float.IsFinite(c);

    private static bool IsFinite(float a, float b, float c, float d) =>
        float.IsFinite(a) && float.IsFinite(b) && float.IsFinite(c) && float.IsFinite(d);
}
