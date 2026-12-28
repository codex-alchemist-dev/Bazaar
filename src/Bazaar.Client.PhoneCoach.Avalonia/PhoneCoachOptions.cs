namespace Bazaar.Client.PhoneCoach.Avalonia;

/// <summary>
/// The sizes the strip, the peek and the coach use (doc 93: views never carry literals). Defaults are the initial values, to be tuned on
/// devices; a theme or motion document may replace the record through the normal scopes. Type comes from the phone type tokens
/// (<c>font.size.phone.*</c>, doc 101 section 6.1). Colours come from the doc 93 keys listed below (<c>Bazaar.Strip.*</c>,
/// <c>Bazaar.Coach.*</c>, <c>Bazaar.Accent</c>), which the theme generator installs as aliases of the shared tokens: the strip is
/// translucent chrome on the material tint, the coach card an overlay surface.
/// </summary>
public sealed record PhoneCoachOptions
{
    /// <summary>Theme resource key for the strip background's tint, drawn at <c>material.opacity</c> (doc 93 Materials).</summary>
    public const string StripSurfaceToken = "Bazaar.Strip.Surface";

    /// <summary>Theme resource key for the current chat's name.</summary>
    public const string StripTextToken = "Bazaar.Strip.Text";

    /// <summary>Theme resource key for the neighbours' names and the swipe hint.</summary>
    public const string StripMutedToken = "Bazaar.Strip.TextMuted";

    /// <summary>Theme resource key for the accent: the current name's underline and the peek edge.</summary>
    public const string AccentToken = "Bazaar.Accent";

    /// <summary>Theme resource key for the coach card surface.</summary>
    public const string CoachSurfaceToken = "Bazaar.Coach.Surface";

    /// <summary>Theme resource key for the coach card text.</summary>
    public const string CoachTextToken = "Bazaar.Coach.Text";

    /// <summary>Theme resource key for the dimmed backdrop behind the coach card, drawn at <see cref="ScrimOpacityToken"/>.</summary>
    public const string CoachScrimToken = "Bazaar.Coach.Scrim";

    /// <summary>Theme resource key for how opaque the backdrop behind the coach card is (<c>material.scrim.opacity</c>).</summary>
    public const string ScrimOpacityToken = "Bazaar.material.scrim.opacity";

    // The bundled themes' material.scrim.opacity, used until (or unless) the theme supplies the token.
    internal const double ScrimOpacityFallback = 0.4;

    /// <summary>Strip height in dp. The names are its tap targets, so it is never under the 48 dp minimum (doc 93 Targets).</summary>
    public double StripHeightDp { get; init; } = 48;

    /// <summary>Width of a neighbouring page's visible edge at the left and right of the pager (doc 93: "a few pixels"), in dp.</summary>
    public double PeekWidthDp { get; init; } = 6;

    /// <summary>
    /// Opacity of the peek edge next to the current page and of the coach's progress line, 0 to 1. Not used for the strip's neighbour
    /// names: they take the <c>Bazaar.Strip.TextMuted</c> colour at full opacity, so they keep 4.5:1 on the strip.
    /// </summary>
    public double MutedOpacity { get; init; } = 0.55;

    /// <summary>Space between names in the strip, in dp.</summary>
    public double StripSpacingDp { get; init; } = 16;

    /// <summary>Coach card width cap in dp, so it stays a card on an unfolded screen.</summary>
    public double CoachMaxWidthDp { get; init; } = 360;

    /// <summary>Coach card inner padding in dp.</summary>
    public double CoachPaddingDp { get; init; } = 20;

    /// <summary>Coach card corner radius in dp.</summary>
    public double CoachCornerDp { get; init; } = 16;

    /// <summary>The shipped defaults.</summary>
    public static PhoneCoachOptions Default { get; } = new();
}
