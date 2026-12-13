namespace Bazaar.Client.PhoneCoach.Avalonia;

/// <summary>
/// The sizes the strip, the peek and the coach use (doc 93: views never carry literals). Defaults are the initial values, to be tuned on
/// devices; a theme or motion document may replace the record through the normal scopes. Colours come from the theme's token brushes
/// (doc 101 section 2), listed below: the strip is a pane surface, the coach card an overlay.
/// </summary>
public sealed record PhoneCoachOptions
{
    /// <summary>Theme resource key for the strip background.</summary>
    public const string StripSurfaceToken = "Bazaar.brush.color.background.surface";

    /// <summary>Theme resource key for the current chat's name.</summary>
    public const string StripTextToken = "Bazaar.brush.color.text.primary";

    /// <summary>Theme resource key for the neighbours' names and the swipe hint.</summary>
    public const string StripMutedToken = "Bazaar.brush.color.text.secondary";

    /// <summary>Theme resource key for the accent: the current name's underline and the peek edge.</summary>
    public const string AccentToken = "Bazaar.brush.color.accent.default";

    /// <summary>Theme resource key for the coach card surface.</summary>
    public const string CoachSurfaceToken = "Bazaar.brush.color.surface.overlay";

    /// <summary>Theme resource key for the coach card text.</summary>
    public const string CoachTextToken = "Bazaar.brush.color.text.primary";

    /// <summary>Theme resource key for the dimmed backdrop behind the coach card, drawn at <see cref="ScrimOpacityToken"/>.</summary>
    public const string CoachScrimToken = "Bazaar.brush.color.background.base";

    /// <summary>Theme resource key for how opaque the backdrop behind the coach card is (<c>material.scrim.opacity</c>).</summary>
    public const string ScrimOpacityToken = "Bazaar.material.scrim.opacity";

    // The bundled themes' material.scrim.opacity, used until (or unless) the theme supplies the token.
    internal const double ScrimOpacityFallback = 0.4;

    /// <summary>Strip height in dp.</summary>
    public double StripHeightDp { get; init; } = 40;

    /// <summary>Width of a neighbouring page's visible edge at the left and right of the pager (doc 93: "a few pixels"), in dp.</summary>
    public double PeekWidthDp { get; init; } = 6;

    /// <summary>Opacity of the neighbours' names and the peek edge next to the current page, 0 to 1.</summary>
    public double MutedOpacity { get; init; } = 0.55;

    /// <summary>Strip text size in dp.</summary>
    public double StripFontSize { get; init; } = 15;

    /// <summary>Space between names in the strip, in dp.</summary>
    public double StripSpacingDp { get; init; } = 16;

    /// <summary>Coach card width cap in dp, so it stays a card on an unfolded screen.</summary>
    public double CoachMaxWidthDp { get; init; } = 360;

    /// <summary>Coach card inner padding in dp.</summary>
    public double CoachPaddingDp { get; init; } = 20;

    /// <summary>Coach card corner radius in dp.</summary>
    public double CoachCornerDp { get; init; } = 16;

    /// <summary>Coach title size in dp.</summary>
    public double CoachTitleSize { get; init; } = 20;

    /// <summary>Coach body size in dp.</summary>
    public double CoachBodySize { get; init; } = 16;

    /// <summary>The shipped defaults.</summary>
    public static PhoneCoachOptions Default { get; } = new();
}
