using Avalonia.Media;
using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation;

/// <summary>
/// The night sky's own colours (doc 19, doc 93 Void): the true-black ground from the renderer's theme and the star titles drawn over
/// it. The sky stays black on every app theme, so these are renderer palette data, not app theme tokens; the pane chrome around the
/// sky (the node list, notices) uses theme tokens. The literal scan allows this one file for that reason.
/// </summary>
internal static class ConstellationSkyPalette
{
    private static readonly NightSkyTheme _theme = ConstellationNodeStyles.DefaultTheme;

    /// <summary>The sky behind the stars, from the renderer theme's background.</summary>
    public static IBrush Background { get; } = new SolidColorBrush(ToColor(_theme.Background.R, _theme.Background.G, _theme.Background.B));

    /// <summary>Star titles drawn over the sky: a cool near-white that reads on the black ground.</summary>
    public static IBrush Title { get; } = new SolidColorBrush(Color.FromRgb(220, 226, 240));

    private static Color ToColor(float r, float g, float b, byte alpha = 255) => Color.FromArgb(
        alpha,
        (byte)Math.Clamp((int)Math.Round(r * 255f), 0, 255),
        (byte)Math.Clamp((int)Math.Round(g * 255f), 0, 255),
        (byte)Math.Clamp((int)Math.Round(b * 255f), 0, 255));
}
