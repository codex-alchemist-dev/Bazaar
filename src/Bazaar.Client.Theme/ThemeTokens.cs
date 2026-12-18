namespace Bazaar.Client.Theme;

/// <summary>The kinds of value a token may hold in a theme file.</summary>
public enum TokenKind
{
    /// <summary>#RRGGBB or #RRGGBBAA.</summary>
    Colour,

    /// <summary>A font family name: letters, digits, spaces, underscores and hyphens, starting with a letter.</summary>
    FontFamily,

    /// <summary>An integer from 0 to 256 (pixels).</summary>
    Length,

    /// <summary>true or false.</summary>
    Flag,

    /// <summary>A JSON number within the token's Min and Max (schemaVersion 2). Canonical form has at most three decimals.</summary>
    Number,

    /// <summary>A duration in whole milliseconds, 0 to <see cref="ThemeTokens.MaxDurationMs"/> (schemaVersion 2).</summary>
    Duration,

    /// <summary>One of the token's fixed string choices (schemaVersion 2).</summary>
    Choice,
}

/// <summary>
/// A required token and its kind. Since is the schema version that introduced it; Min and Max bound a Number;
/// Choices lists the allowed values of a Choice.
/// </summary>
public sealed record TokenSpec(
    string Name,
    TokenKind Kind,
    int Since = 1,
    double Min = 0,
    double Max = 0,
    IReadOnlyList<string>? Choices = null);

/// <summary>
/// A foreground token checked against a background token: at 4.5:1 or better in <see cref="ThemeTokens.ContrastPairs"/> (WCAG 2.2
/// AA text), at 3:1 or better in <see cref="ThemeTokens.GraphicContrastPairs"/> (WCAG 2.2 non-text contrast).
/// </summary>
public sealed record ContrastPair(string Foreground, string Background);

/// <summary>
/// The required token list (docs/design/27-client-architecture.md, Theme file; docs/design/93-client-visual-system-and-motion.md,
/// Theme file additions; docs/design/100-desktop-shell-navigation-and-design-language.md, section 4;
/// docs/design/101-ui-revamp-tokens-control-themes-icons.md, sections 2 and 6.1). Each version is additive: schemaVersion 2
/// adds the hue, material, motion and layout tokens, schemaVersion 3 the semantic layer (surface ladder, border, text, accent
/// and state roles, focus ring, elevation, type scale and row sizes), schemaVersion 4 the phone type scale. An older file is
/// migrated by filling the newer tokens (<see cref="ThemeDefaults"/>): version 2 tokens take defaults, version 3 tokens are
/// derived from the file's own colours, version 4 tokens take the doc 93 phone scale. A file must hold exactly the tokens of its own version, so unknown tokens are rejected and a typo
/// cannot pass silently.
/// </summary>
public static class ThemeTokens
{
    /// <summary>The current schema version; every loaded theme is migrated to it.</summary>
    public const int SchemaVersion = 4;

    /// <summary>The oldest schema version this build still reads (and migrates).</summary>
    public const int MinSchemaVersion = 1;

    /// <summary>Number of explicit hue tokens, color.hue.0 to color.hue.11.</summary>
    public const int HueCount = 12;

    /// <summary>Largest accepted duration token value, in milliseconds.</summary>
    public const int MaxDurationMs = 5000;

    /// <summary>
    /// Safety floor (doc 93): the reduced-motion cross-fade is at most this long. A theme may shorten it, never lengthen it.
    /// </summary>
    public const int ReducedDurationFloorMs = 90;

    /// <summary>Contrast floor for graphics (WCAG 2.2 non-text contrast).</summary>
    public const double MinimumGraphicContrastRatio = 3.0;

    /// <summary>The colours the hue family must pass against, as text (4.5:1) and as a graphic (3:1).</summary>
    public static readonly IReadOnlyList<string> HueBackgrounds =
        ["color.background.base", "color.background.surface", "color.background.editor"];

    /// <summary>Text tokens that must stay readable on a translucent material at the worst-case backdrop.</summary>
    public static readonly IReadOnlyList<string> MaterialTextTokens =
        ["color.text.primary", "color.text.secondary", "color.text.accent"];

    /// <summary>The name of hue token <paramref name="index"/>, 0 to 11.</summary>
    public static string HueToken(int index) => "color.hue." + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The schemaVersion 1 tokens, unchanged.</summary>
    public static IEnumerable<TokenSpec> V1 => Required.Where(spec => spec.Since == 1);

    /// <summary>The tokens a file of the given schema version must hold.</summary>
    public static IEnumerable<TokenSpec> For(int schemaVersion) => Required.Where(spec => spec.Since <= schemaVersion);

    /// <summary>WCAG 2.2 AA minimum for body text.</summary>
    public const double MinimumContrastRatio = 4.5;

    /// <summary>Largest accepted layout.* extent (sidebar, strip and sheet sizes), in device-independent pixels.</summary>
    public const double MaxLayoutExtent = 1024.0;

    /// <summary>Largest accepted elevation.*.y shadow offset, in device-independent pixels.</summary>
    public const double MaxElevationOffset = 64.0;

    /// <summary>Largest accepted elevation.*.blur shadow blur radius, in device-independent pixels.</summary>
    public const double MaxElevationBlur = 128.0;

    /// <summary>Largest accepted length token value, in pixels.</summary>
    public const int MaxLength = 256;

    /// <summary>Smallest and largest accepted phone type size (<c>font.size.phone.*</c>), in device-independent pixels.</summary>
    public const double MinPhoneTypeSize = 8.0;

    /// <inheritdoc cref="MinPhoneTypeSize"/>
    public const double MaxPhoneTypeSize = 64.0;

    /// <summary>Largest accepted phone line height (<c>font.lineheight.phone.*</c>), in device-independent pixels.</summary>
    public const double MaxPhoneLineHeight = 96.0;

    /// <summary>
    /// The phone type scale (schemaVersion 4; doc 93 "Type, spacing and shape": body 15/22 on phone, small 12, headings 22 and 18;
    /// doc 101 section 6.1). Phone views read only these; the desktop ramp is unchanged.
    /// </summary>
    public static readonly IReadOnlyList<string> PhoneTypeTokens =
    [
        "font.size.phone.body",
        "font.size.phone.small",
        "font.size.phone.heading",
        "font.size.phone.title",
        "font.lineheight.phone.body",
    ];

    /// <summary>Allowed values of material.mode; they mirror the client.materials setting (auto, translucent, opaque).</summary>
    public static readonly IReadOnlyList<string> MaterialModes = ["auto", "translucent", "opaque"];

    public static readonly IReadOnlyList<TokenSpec> Required =
    [
        new("color.background.base", TokenKind.Colour),
        new("color.background.surface", TokenKind.Colour),
        new("color.background.editor", TokenKind.Colour),
        new("color.text.primary", TokenKind.Colour),
        new("color.text.secondary", TokenKind.Colour),
        new("color.text.accent", TokenKind.Colour),
        new("color.border.default", TokenKind.Colour),
        new("color.accent.default", TokenKind.Colour),
        new("color.badge.owner.background", TokenKind.Colour),
        new("color.badge.owner.text", TokenKind.Colour),
        new("color.badge.agent.background", TokenKind.Colour),
        new("color.badge.agent.text", TokenKind.Colour),
        new("color.badge.system.background", TokenKind.Colour),
        new("color.badge.system.text", TokenKind.Colour),
        new("color.health.healthy.background", TokenKind.Colour),
        new("color.health.healthy.text", TokenKind.Colour),
        new("color.health.degraded.background", TokenKind.Colour),
        new("color.health.degraded.text", TokenKind.Colour),
        new("color.health.failing.background", TokenKind.Colour),
        new("color.health.failing.text", TokenKind.Colour),
        new("color.health.recovering.background", TokenKind.Colour),
        new("color.health.recovering.text", TokenKind.Colour),
        new("color.health.frozen.background", TokenKind.Colour),
        new("color.health.frozen.text", TokenKind.Colour),
        new("color.health.unobserved.background", TokenKind.Colour),
        new("color.health.unobserved.text", TokenKind.Colour),
        new("color.syntax.keyword", TokenKind.Colour),
        new("color.syntax.string", TokenKind.Colour),
        new("color.syntax.comment", TokenKind.Colour),
        new("color.syntax.number", TokenKind.Colour),
        new("color.syntax.type", TokenKind.Colour),
        new("color.syntax.default", TokenKind.Colour),
        new("font.family.ui", TokenKind.FontFamily),
        new("font.family.mono", TokenKind.FontFamily),
        new("font.size.body", TokenKind.Length),
        new("font.size.small", TokenKind.Length),
        new("space.xs", TokenKind.Length),
        new("space.sm", TokenKind.Length),
        new("space.md", TokenKind.Length),
        new("space.lg", TokenKind.Length),
        new("radius.sm", TokenKind.Length),
        new("radius.md", TokenKind.Length),
        new("reducedMotion", TokenKind.Flag),
        .. HueSpecs(),
        new("color.hue.lightness", TokenKind.Number, 2, 0.2, 0.95),
        new("color.hue.chroma", TokenKind.Number, 2, 0.0, 0.4),
        new("color.hue.origin", TokenKind.Number, 2, 0.0, 360.0),
        new("material.mode", TokenKind.Choice, 2, Choices: MaterialModes),
        new("material.tint", TokenKind.Colour, 2),
        new("material.opacity", TokenKind.Number, 2, 0.0, 1.0),
        new("material.fallback.chrome", TokenKind.Colour, 2),
        new("material.fallback.sheet", TokenKind.Colour, 2),
        new("motion.duration.hover", TokenKind.Duration, 2),
        new("motion.duration.palette", TokenKind.Duration, 2),
        new("motion.duration.tab", TokenKind.Duration, 2),
        new("motion.duration.message", TokenKind.Duration, 2),
        new("motion.duration.sheet", TokenKind.Duration, 2),
        new("motion.duration.swipe", TokenKind.Duration, 2),
        new("motion.duration.reduced", TokenKind.Duration, 2),
        new("motion.spring.stiffness", TokenKind.Number, 2, 50.0, 1000.0),
        new("motion.spring.damping", TokenKind.Number, 2, 0.5, 1.2),
        new("motion.scale.desktop", TokenKind.Number, 2, 0.0, 1.0),
        new("motion.liquid.squash.max", TokenKind.Number, 2, 0.0, 0.5),
        new("motion.liquid.stretch.max", TokenKind.Number, 2, 0.0, 0.5),
        new("motion.liquid.ripple.size", TokenKind.Length, 2),
        new("motion.liquid.ripple.duration", TokenKind.Duration, 2),
        new("motion.liquid.merge.softness", TokenKind.Number, 2, 0.0, 1.0),
        new("layout.sidebar.width.expanded", TokenKind.Number, 2, 0.0, MaxLayoutExtent),
        new("layout.sidebar.width.collapsed", TokenKind.Number, 2, 0.0, MaxLayoutExtent),
        new("layout.strip.height", TokenKind.Number, 2, 0.0, MaxLayoutExtent),
        new("layout.sheet.width", TokenKind.Number, 2, 0.0, MaxLayoutExtent),
        new("layout.sheet.side.width", TokenKind.Number, 2, 0.0, MaxLayoutExtent),
        new("material.scrim.opacity", TokenKind.Number, 2, 0.0, 1.0),
        new("gesture.sheet.dismiss.fraction", TokenKind.Number, 2, 0.05, 0.95),
        new("color.surface.sunken", TokenKind.Colour, 3),
        new("color.surface.raised", TokenKind.Colour, 3),
        new("color.surface.overlay", TokenKind.Colour, 3),
        new("color.border.subtle", TokenKind.Colour, 3),
        new("color.border.strong", TokenKind.Colour, 3),
        new("color.text.muted", TokenKind.Colour, 3),
        new("color.text.disabled", TokenKind.Colour, 3),
        new("color.text.danger", TokenKind.Colour, 3),
        new("color.text.on.accent", TokenKind.Colour, 3),
        new("color.accent.hover", TokenKind.Colour, 3),
        new("color.accent.pressed", TokenKind.Colour, 3),
        new("color.accent.subtle", TokenKind.Colour, 3),
        new("color.state.hover", TokenKind.Colour, 3),
        new("color.state.pressed", TokenKind.Colour, 3),
        new("color.state.selected", TokenKind.Colour, 3),
        new("color.focus.ring", TokenKind.Colour, 3),
        new("focus.ring.width", TokenKind.Length, 3),
        new("focus.ring.offset", TokenKind.Length, 3),
        new("elevation.raised.y", TokenKind.Number, 3, 0.0, MaxElevationOffset),
        new("elevation.raised.blur", TokenKind.Number, 3, 0.0, MaxElevationBlur),
        new("elevation.raised.opacity", TokenKind.Number, 3, 0.0, 1.0),
        new("elevation.overlay.y", TokenKind.Number, 3, 0.0, MaxElevationOffset),
        new("elevation.overlay.blur", TokenKind.Number, 3, 0.0, MaxElevationBlur),
        new("elevation.overlay.opacity", TokenKind.Number, 3, 0.0, 1.0),
        new("font.family.heading", TokenKind.FontFamily, 3),
        new("font.size.caption", TokenKind.Length, 3),
        new("font.size.label", TokenKind.Length, 3),
        new("font.size.heading", TokenKind.Length, 3),
        new("font.size.title", TokenKind.Length, 3),
        new("font.size.display", TokenKind.Length, 3),
        new("font.size.mono", TokenKind.Length, 3),
        new("space.xl", TokenKind.Length, 3),
        new("space.xxl", TokenKind.Length, 3),
        new("radius.lg", TokenKind.Length, 3),
        new("layout.row.height", TokenKind.Number, 3, 0.0, MaxLayoutExtent),
        new("layout.listrow.height", TokenKind.Number, 3, 0.0, MaxLayoutExtent),
        new("layout.tabstrip.height", TokenKind.Number, 3, 0.0, MaxLayoutExtent),
        new("layout.statusbar.height", TokenKind.Number, 3, 0.0, MaxLayoutExtent),
        new("font.size.phone.body", TokenKind.Number, 4, MinPhoneTypeSize, MaxPhoneTypeSize),
        new("font.size.phone.small", TokenKind.Number, 4, MinPhoneTypeSize, MaxPhoneTypeSize),
        new("font.size.phone.heading", TokenKind.Number, 4, MinPhoneTypeSize, MaxPhoneTypeSize),
        new("font.size.phone.title", TokenKind.Number, 4, MinPhoneTypeSize, MaxPhoneTypeSize),
        new("font.lineheight.phone.body", TokenKind.Number, 4, MinPhoneTypeSize, MaxPhoneLineHeight),
    ];

    private static IEnumerable<TokenSpec> HueSpecs()
    {
        for (int i = 0; i < HueCount; i++)
        {
            yield return new TokenSpec(HueToken(i), TokenKind.Colour, 2);
        }
    }

    /// <summary>
    /// Text pairs checked for contrast. Every pair must be opaque and reach MinimumContrastRatio.
    /// Syntax colours are checked against the editor background because Monaco paints them there.
    /// </summary>
    public static readonly IReadOnlyList<ContrastPair> ContrastPairs =
    [
        new("color.text.primary", "color.background.base"),
        new("color.text.primary", "color.background.surface"),
        new("color.text.primary", "color.background.editor"),
        new("color.text.secondary", "color.background.base"),
        new("color.text.secondary", "color.background.surface"),
        new("color.text.accent", "color.background.base"),
        new("color.badge.owner.text", "color.badge.owner.background"),
        new("color.badge.agent.text", "color.badge.agent.background"),
        new("color.badge.system.text", "color.badge.system.background"),
        new("color.health.healthy.text", "color.health.healthy.background"),
        new("color.health.degraded.text", "color.health.degraded.background"),
        new("color.health.failing.text", "color.health.failing.background"),
        new("color.health.recovering.text", "color.health.recovering.background"),
        new("color.health.frozen.text", "color.health.frozen.background"),
        new("color.health.unobserved.text", "color.health.unobserved.background"),
        new("color.syntax.keyword", "color.background.editor"),
        new("color.syntax.string", "color.background.editor"),
        new("color.syntax.comment", "color.background.editor"),
        new("color.syntax.number", "color.background.editor"),
        new("color.syntax.type", "color.background.editor"),
        new("color.syntax.default", "color.background.editor"),
        new("color.text.primary", "color.surface.sunken"),
        new("color.text.primary", "color.surface.raised"),
        new("color.text.primary", "color.surface.overlay"),
        new("color.text.secondary", "color.surface.raised"),
        new("color.text.secondary", "color.surface.overlay"),
        new("color.text.muted", "color.background.base"),
        new("color.text.muted", "color.background.surface"),
        new("color.text.muted", "color.surface.raised"),
        new("color.text.danger", "color.background.surface"),
        new("color.text.on.accent", "color.accent.default"),
        new("color.text.on.accent", "color.accent.hover"),
        new("color.text.on.accent", "color.accent.pressed"),
        new("color.text.primary", "color.accent.subtle"),
        new("color.text.primary", "color.state.hover"),
        new("color.text.primary", "color.state.pressed"),
        new("color.text.primary", "color.state.selected"),
    ];

    /// <summary>
    /// Graphic pairs (schemaVersion 3), checked at <see cref="MinimumGraphicContrastRatio"/>: the strong border bounds controls
    /// and inputs, and the focus ring must be visible wherever focus can land.
    /// </summary>
    public static readonly IReadOnlyList<ContrastPair> GraphicContrastPairs =
    [
        new("color.border.strong", "color.background.surface"),
        new("color.focus.ring", "color.background.base"),
        new("color.focus.ring", "color.background.surface"),
    ];
}
