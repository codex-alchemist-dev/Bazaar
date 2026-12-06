namespace Bazaar.Client.Constellation;

/// <summary>
/// Display placement for the Constellation pane (doc 19): the server layout's positions are spread over the canvas and pushed apart to a
/// minimum spacing, and each title is put on the side of its star where it crosses no link and no other star or title. Pure and
/// deterministic; the server layout is never changed.
/// </summary>
public static class ConstellationSpread
{
    /// <summary>A title's box, in canvas pixels.</summary>
    public readonly record struct LabelBox(double X, double Y, double Width, double Height);

    /// <summary>
    /// Maps the layout positions onto the rectangle (<paramref name="left"/>, <paramref name="top"/>)-(<paramref name="right"/>,
    /// <paramref name="bottom"/>), each axis on its own so the stars use the whole canvas, then separates any two closer than
    /// <paramref name="minSpacing"/> and keeps every star inside the rectangle.
    /// </summary>
    public static Dictionary<string, (float X, float Y)> Place(
        IReadOnlyList<(string Id, float X, float Y)> nodes, double left, double top, double right, double bottom, double minSpacing)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var result = new Dictionary<string, (float X, float Y)>(nodes.Count, StringComparer.Ordinal);
        if (nodes.Count == 0) return result;

        float minX = nodes.Min(n => n.X), maxX = nodes.Max(n => n.X);
        float minY = nodes.Min(n => n.Y), maxY = nodes.Max(n => n.Y);
        double width = right - left;
        double height = bottom - top;
        var px = new double[nodes.Count];
        var py = new double[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            px[i] = maxX - minX > 1e-6f ? left + ((nodes[i].X - minX) / (maxX - minX) * width) : left + (width / 2);
            py[i] = maxY - minY > 1e-6f ? top + ((nodes[i].Y - minY) / (maxY - minY) * height) : top + (height / 2);
        }

        for (int pass = 0; pass < 120; pass++)
        {
            bool moved = false;
            for (int i = 0; i < nodes.Count; i++)
            {
                for (int j = i + 1; j < nodes.Count; j++)
                {
                    double dx = px[j] - px[i];
                    double dy = py[j] - py[i];
                    double d = Math.Sqrt((dx * dx) + (dy * dy));
                    if (d >= minSpacing) continue;
                    if (d < 1e-6)
                    {
                        // Coincident stars leave along a fixed angle per pair, so the result does not depend on chance.
                        double angle = (i + 1) * 2.399963 + j;
                        dx = Math.Cos(angle);
                        dy = Math.Sin(angle);
                        d = 1;
                    }

                    double push = (minSpacing - d) / 2;
                    px[i] -= dx / d * push;
                    py[i] -= dy / d * push;
                    px[j] += dx / d * push;
                    py[j] += dy / d * push;
                    moved = true;
                }
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                px[i] = Math.Clamp(px[i], left, right);
                py[i] = Math.Clamp(py[i], top, bottom);
            }

            if (!moved) break;
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            result[nodes[i].Id] = ((float)px[i], (float)py[i]);
        }

        return result;
    }

    /// <summary>
    /// Chooses, for each star, the side of it (right, left, above, below) where its title box meets no link, no other star and no
    /// title already placed. When no side is clear the one with the fewest crossings is used. Stars are placed in the order given.
    /// </summary>
    public static Dictionary<string, LabelBox> PlaceLabels(
        IReadOnlyList<(string Id, double X, double Y, double LabelWidth, double LabelHeight)> stars,
        IReadOnlyList<(string From, string To)> links,
        double starRadius,
        double canvasWidth,
        double canvasHeight)
    {
        ArgumentNullException.ThrowIfNull(stars);
        ArgumentNullException.ThrowIfNull(links);
        var at = stars.ToDictionary(s => s.Id, s => (s.X, s.Y), StringComparer.Ordinal);
        var segments = links.Where(l => at.ContainsKey(l.From) && at.ContainsKey(l.To)).Select(l => (A: at[l.From], B: at[l.To])).ToList();
        var placed = new Dictionary<string, LabelBox>(StringComparer.Ordinal);
        const double gap = 6;

        foreach (var star in stars)
        {
            double w = star.LabelWidth;
            double h = star.LabelHeight;
            var candidates = new[]
            {
                new LabelBox(star.X + starRadius + gap, star.Y - (h / 2), w, h),
                new LabelBox(star.X - starRadius - gap - w, star.Y - (h / 2), w, h),
                new LabelBox(star.X - (w / 2), star.Y - starRadius - gap - h, w, h),
                new LabelBox(star.X - (w / 2), star.Y + starRadius + gap, w, h),
            };

            LabelBox best = candidates[0];
            int bestScore = int.MaxValue;
            foreach (var box in candidates)
            {
                int score = 0;
                if (box.X < 0 || box.Y < 0 || box.X + box.Width > canvasWidth || box.Y + box.Height > canvasHeight) score += 100;
                foreach (var other in stars)
                {
                    if (other.Id == star.Id) continue;
                    if (Overlaps(box, other.X - starRadius, other.Y - starRadius, starRadius * 2, starRadius * 2)) score += 10;
                }

                foreach (var (otherId, otherBox) in placed)
                {
                    if (Overlaps(box, otherBox.X, otherBox.Y, otherBox.Width, otherBox.Height)) score += 10;
                }

                foreach (var (a, b) in segments)
                {
                    if (SegmentHits(a, b, box)) score += 3;
                }

                if (score < bestScore)
                {
                    bestScore = score;
                    best = box;
                    if (score == 0) break;
                }
            }

            placed[star.Id] = best;
        }

        return placed;
    }

    private static bool Overlaps(LabelBox a, double x, double y, double w, double h) =>
        a.X < x + w && x < a.X + a.Width && a.Y < y + h && y < a.Y + a.Height;

    // Samples the segment; a 4px step is finer than any title is tall.
    private static bool SegmentHits((double X, double Y) a, (double X, double Y) b, LabelBox box)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double length = Math.Sqrt((dx * dx) + (dy * dy));
        int steps = Math.Max(1, (int)(length / 4));
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            double x = a.X + (dx * t);
            double y = a.Y + (dy * t);
            if (x >= box.X && x <= box.X + box.Width && y >= box.Y && y <= box.Y + box.Height) return true;
        }

        return false;
    }
}
