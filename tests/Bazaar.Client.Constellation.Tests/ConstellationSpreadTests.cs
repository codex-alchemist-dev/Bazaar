namespace Bazaar.Client.Constellation.Tests;

public sealed class ConstellationSpreadTests
{
    [Fact]
    public void A_bunch_is_spread_over_the_rectangle_with_the_minimum_spacing()
    {
        var nodes = new List<(string, float, float)> { ("a", 0.50f, 0.50f), ("b", 0.51f, 0.50f), ("c", 0.50f, 0.51f), ("far", 5f, 5f) };

        var placed = ConstellationSpread.Place(nodes, 20, 30, 400, 300, 72);

        var points = placed.Values.ToList();
        Assert.All(points, p => Assert.InRange(p.X, 20, 400));
        Assert.All(points, p => Assert.InRange(p.Y, 30, 300));
        for (int i = 0; i < points.Count; i++)
        {
            for (int j = i + 1; j < points.Count; j++)
            {
                Assert.True(Math.Sqrt(Math.Pow(points[i].X - points[j].X, 2) + Math.Pow(points[i].Y - points[j].Y, 2)) >= 71);
            }
        }
    }

    [Fact]
    public void Coincident_nodes_separate_and_the_result_is_the_same_every_time()
    {
        var nodes = new List<(string, float, float)> { ("a", 1f, 1f), ("b", 1f, 1f), ("c", 1f, 1f) };

        var first = ConstellationSpread.Place(nodes, 0, 0, 500, 500, 72);
        var second = ConstellationSpread.Place(nodes, 0, 0, 500, 500, 72);

        Assert.Equal(first, second);
        Assert.NotEqual(first["a"], first["b"]);
    }

    [Fact]
    public void A_title_moves_to_the_side_that_crosses_no_link()
    {
        // A link runs to the right of star a, so its title goes left (or above or below), never over the link.
        var stars = new List<(string, double, double, double, double)> { ("a", 200, 100, 80, 14), ("b", 360, 100, 80, 14) };
        var links = new List<(string, string)> { ("a", "b") };

        var boxes = ConstellationSpread.PlaceLabels(stars, links, 6, 600, 300);

        var box = boxes["a"];
        Assert.False(box.X < 360 && box.X + box.Width > 200 && box.Y <= 100 && box.Y + box.Height >= 100, "the title sits on the link");
    }
}
