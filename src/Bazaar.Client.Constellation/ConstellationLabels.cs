namespace Bazaar.Client.Constellation;

/// <summary>
/// The pure part of the label pass on the Vulkan path: which stars get a title, in what order. Titles are drawn by the pane
/// (Avalonia text) and placed by <see cref="ConstellationSpread.PlaceLabels"/>; this type only decides the budget.
/// </summary>
public static class ConstellationLabels
{
    /// <summary>Most titles drawn in one frame, so a large graph stays responsive.</summary>
    public const int MaxTitlesPerFrame = 200;

    /// <summary>Titles are cut to this width in device-independent pixels, with an ellipsis.</summary>
    public const double MaxTitleWidthPixels = 150;

    /// <summary>
    /// The stars nearest the point (<paramref name="centreX"/>, <paramref name="centreY"/>), nearest first, at most
    /// <paramref name="count"/>. Ties keep the input order.
    /// </summary>
    public static IReadOnlyList<string> NearestToCentre(IEnumerable<(string Id, double X, double Y)> stars, double centreX, double centreY, int count)
    {
        ArgumentNullException.ThrowIfNull(stars);
        if (count <= 0)
        {
            return [];
        }

        return stars
            .Select((star, order) => (star.Id, Distance: ((star.X - centreX) * (star.X - centreX)) + ((star.Y - centreY) * (star.Y - centreY)), Order: order))
            .OrderBy(entry => entry.Distance)
            .ThenBy(entry => entry.Order)
            .Take(count)
            .Select(entry => entry.Id)
            .ToList();
    }
}
