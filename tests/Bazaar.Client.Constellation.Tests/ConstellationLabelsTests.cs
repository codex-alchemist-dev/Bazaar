namespace Bazaar.Client.Constellation.Tests;

public class ConstellationLabelsTests
{
    [Fact]
    public void The_stars_nearest_the_centre_come_first_up_to_the_count()
    {
        var stars = new List<(string Id, double X, double Y)> { ("far", 100.0, 100.0), ("near", 1.0, 1.0), ("mid", 5.0, 5.0) };

        var ids = ConstellationLabels.NearestToCentre(stars, 0, 0, 2);

        Assert.Equal(new List<string> { "near", "mid" }, ids);
    }

    [Fact]
    public void Ties_keep_the_input_order()
    {
        var stars = new List<(string Id, double X, double Y)> { ("first", 2.0, 0.0), ("second", 0.0, 2.0), ("third", -2.0, 0.0) };

        Assert.Equal(new List<string> { "first", "second", "third" }, ConstellationLabels.NearestToCentre(stars, 0, 0, 10));
    }

    [Fact]
    public void A_zero_or_negative_budget_gives_no_titles()
    {
        Assert.Empty(ConstellationLabels.NearestToCentre(new List<(string Id, double X, double Y)> { ("a", 0.0, 0.0) }, 0, 0, 0));
        Assert.Empty(ConstellationLabels.NearestToCentre(new List<(string Id, double X, double Y)> { ("a", 0.0, 0.0) }, 0, 0, -3));
    }

    [Fact]
    public void The_frame_budget_is_two_hundred_titles()
    {
        Assert.Equal(200, ConstellationLabels.MaxTitlesPerFrame);
    }
}
