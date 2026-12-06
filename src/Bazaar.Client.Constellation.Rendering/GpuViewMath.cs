namespace Bazaar.Constellation.Rendering;

/// <summary>
/// The pure arithmetic behind the Vulkan camera path. Graph positions are scaled by <c>scale</c> before they reach the GPU, so
/// that the camera can frame small layouts at a zoom the camera allows; a click maps back by dividing by the same scale.
/// </summary>
public static class GpuViewMath
{
    /// <summary>Share of the smaller half-surface the framed graph may fill, leaving room at the edges.</summary>
    public const double FitFraction = 0.45;

    /// <summary>
    /// The scale that frames a layout whose largest distance from its centre is <paramref name="extent"/> so it fills
    /// <see cref="FitFraction"/> of the smaller surface side at zoom 1. A zero extent is treated as a tiny one.
    /// </summary>
    public static double FitScale(double extent, double widthPixels, double heightPixels)
    {
        double safeExtent = Math.Max(extent, 1e-6);
        return FitFraction * Math.Min(widthPixels, heightPixels) / safeExtent;
    }

    /// <summary>Maps a scaled (camera) coordinate back to the layout coordinate it was built from.</summary>
    public static (float X, float Y) ToLayout(float worldX, float worldY, double scale) =>
        ((float)(worldX / scale), (float)(worldY / scale));
}
