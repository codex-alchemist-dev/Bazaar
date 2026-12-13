using System.Globalization;

namespace Bazaar.Client.Theme;

/// <summary>
/// Migration of older theme files. schemaVersion 2 tokens take defaults that keep the old look: the material is opaque (tint
/// and fallbacks are the theme's own surface), so nothing becomes translucent by migration; the hue family and motion tokens
/// take the doc 93 initial values. schemaVersion 3 tokens (the semantic layer) are derived from the file's own colours, so an
/// imported theme keeps its palette: surfaces step from its surface, borders from its border, states from its accent and text.
/// Every derived colour that a contrast rule covers is searched until it passes, with a fallback that passes by construction
/// whenever the file's own version 1 pairs pass. schemaVersion 4 tokens (the phone type scale) take the doc 93 values.
/// </summary>
public static class ThemeDefaults
{
    private const int _searchSteps = 8;

    private static readonly string[] _blackAndWhite = ["#000000", "#FFFFFF"];

    /// <summary>
    /// Fills every schemaVersion 2, 3 and 4 token that <paramref name="tokens"/> lacks; same as
    /// <see cref="Fill(Dictionary{string, string}, ThemeBase, int)"/> from version 1.
    /// </summary>
    public static void Fill(Dictionary<string, string> tokens, ThemeBase polarity) => Fill(tokens, polarity, 1);

    /// <summary>
    /// Fills the tokens of every schema version after <paramref name="fromVersion"/>. Needs the file's own tokens to be present
    /// and valid; the caller checks that first.
    /// </summary>
    public static void Fill(Dictionary<string, string> tokens, ThemeBase polarity, int fromVersion)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (fromVersion < 2)
        {
            FillV2(tokens, polarity);
        }

        if (fromVersion < 3)
        {
            FillV3(tokens, polarity);
        }

        if (fromVersion < 4)
        {
            FillV4(tokens);
        }
    }

    /// <summary>
    /// The schemaVersion 4 phone type scale: the doc 93 values (body 15 on a 22 line, small 12, heading 18, title 22; doc 101
    /// section 6.1). They are type sizes, not colours, so nothing in an older file argues for other values.
    /// </summary>
    private static void FillV4(Dictionary<string, string> tokens)
    {
        tokens["font.size.phone.body"] = "15";
        tokens["font.size.phone.small"] = "12";
        tokens["font.size.phone.heading"] = "18";
        tokens["font.size.phone.title"] = "22";
        tokens["font.lineheight.phone.body"] = "22";
    }

    private static void FillV2(Dictionary<string, string> tokens, ThemeBase polarity)
    {
        string[] surfaces = [.. ThemeTokens.HueBackgrounds.Select(name => tokens[name])];
        double chroma = ThemeHues.DefaultChroma;
        double origin = ThemeHues.DefaultOrigin;
        double lightness = ThemeHues.FindLightness(polarity, surfaces, chroma, origin);

        tokens["color.hue.lightness"] = Num(lightness);
        tokens["color.hue.chroma"] = Num(chroma);
        tokens["color.hue.origin"] = Num(origin);
        for (int i = 0; i < ThemeTokens.HueCount; i++)
        {
            tokens[ThemeTokens.HueToken(i)] = ThemeHues.Generate(lightness, chroma, origin, i);
        }

        string surface = tokens["color.background.surface"];
        tokens["material.mode"] = "opaque";
        tokens["material.tint"] = surface;
        tokens["material.opacity"] = "1";
        tokens["material.fallback.chrome"] = surface;
        tokens["material.fallback.sheet"] = surface;

        tokens["motion.duration.hover"] = "80";
        tokens["motion.duration.palette"] = "120";
        tokens["motion.duration.tab"] = "180";
        tokens["motion.duration.message"] = "320";
        tokens["motion.duration.sheet"] = "420";
        tokens["motion.duration.swipe"] = "340";
        tokens["motion.duration.reduced"] = ThemeTokens.ReducedDurationFloorMs.ToString(CultureInfo.InvariantCulture);
        tokens["motion.spring.stiffness"] = "380";
        tokens["motion.spring.damping"] = "0.86";
        tokens["motion.scale.desktop"] = "0.5";
        tokens["motion.liquid.squash.max"] = "0.12";
        tokens["motion.liquid.stretch.max"] = "0.18";
        tokens["motion.liquid.ripple.size"] = "160";
        tokens["motion.liquid.ripple.duration"] = "900";
        tokens["motion.liquid.merge.softness"] = "0.6";

        tokens["layout.sidebar.width.expanded"] = "256";
        tokens["layout.sidebar.width.collapsed"] = "48";
        tokens["layout.strip.height"] = "48";
        tokens["layout.sheet.width"] = "448";
        tokens["layout.sheet.side.width"] = "384";
        tokens["material.scrim.opacity"] = "0.4";
        tokens["gesture.sheet.dismiss.fraction"] = "0.3";
    }

    /// <summary>
    /// Derives the schemaVersion 3 semantic tokens. Dark themes lift surfaces toward the text colour (tonal elevation: shadows
    /// do not show on a black ground); light themes lift them toward white. Colours are mixed in sRGB on their opaque part.
    /// The one version 1 token that changes: a translucent <c>color.accent.default</c> is flattened onto the surface, because
    /// from version 3 an accent fill carries text (<c>color.text.on.accent</c>) and contrast is defined for opaque colours only.
    /// </summary>
    private static void FillV3(Dictionary<string, string> tokens, ThemeBase polarity)
    {
        bool dark = polarity == ThemeBase.Dark;
        string background = Opaque(tokens["color.background.base"]);
        string surface = Opaque(tokens["color.background.surface"]);
        string primary = Opaque(tokens["color.text.primary"]);
        string secondary = Opaque(tokens["color.text.secondary"]);
        string accent = Flatten(tokens["color.accent.default"], surface);
        tokens["color.accent.default"] = accent;
        string border = Flatten(tokens["color.border.default"], surface); // as it shows on the surface
        string lift = dark ? primary : "#FFFFFF";

        string sunken = Lowest(background, dark ? "#000000" : primary, dark ? 0.25 : 0.05, c => Text(primary, c));
        string raised = Lowest(surface, lift, dark ? 0.06 : 0.6, c => Text(primary, c) && Text(secondary, c));
        string overlay = Lowest(surface, lift, dark ? 0.11 : 1.0, c => Text(primary, c) && Text(secondary, c), raised);
        if (ThemeValidator.ContrastRatio(overlay, surface) < ThemeValidator.ContrastRatio(raised, surface))
        {
            overlay = raised; // the searches step on different grids; overlay never sits below raised
        }

        tokens["color.surface.sunken"] = sunken;
        tokens["color.surface.raised"] = raised;
        tokens["color.surface.overlay"] = overlay;

        tokens["color.border.subtle"] = Mix(surface, border, 0.5);
        tokens["color.border.strong"] = Rising(border, primary, 0.2, c => Graphic(c, surface));

        tokens["color.text.muted"] = Lowest(secondary, surface, 0.3, c => Text(c, background) && Text(c, surface) && Text(c, raised));
        tokens["color.text.disabled"] = Mix(secondary, surface, 0.5);
        string[] danger =
        [
            Opaque(tokens["color.health.failing.background"]),
            Opaque(tokens["color.health.failing.text"]),
            Opaque(tokens[ThemeTokens.HueToken(0)]),
        ];
        tokens["color.text.danger"] = danger.Where(c => Text(c, surface)).MaxBy(Chroma) ?? primary; // the reddest that reads

        string onAccent = ThemeValidator.ContrastRatio(background, accent) >= ThemeValidator.ContrastRatio(primary, accent) ? background : primary;
        if (!Text(onAccent, accent))
        {
            onAccent = _blackAndWhite.MaxBy(c => ThemeValidator.ContrastRatio(c, accent))!;
        }

        tokens["color.text.on.accent"] = onAccent;
        tokens["color.accent.hover"] = Lowest(accent, dark ? "#FFFFFF" : "#000000", 0.12, c => Text(onAccent, c));
        tokens["color.accent.pressed"] = Lowest(accent, "#000000", dark ? 0.12 : 0.24, c => Text(onAccent, c));
        tokens["color.accent.subtle"] = Lowest(surface, accent, dark ? 0.18 : 0.12, c => Text(primary, c));

        tokens["color.state.hover"] = Lowest(surface, primary, 0.04, c => Text(primary, c));
        tokens["color.state.pressed"] = Lowest(surface, primary, 0.08, c => Text(primary, c));
        tokens["color.state.selected"] = Lowest(surface, accent, 0.1, c => Text(primary, c));

        string[] ring = [accent, Opaque(tokens["color.text.accent"]), primary];
        tokens["color.focus.ring"] = ring.FirstOrDefault(c => Graphic(c, background) && Graphic(c, surface)) ?? primary;
        tokens["focus.ring.width"] = "2";
        tokens["focus.ring.offset"] = "2";

        tokens["elevation.raised.y"] = "1";
        tokens["elevation.raised.blur"] = "3";
        tokens["elevation.raised.opacity"] = dark ? "0.5" : "0.08";
        tokens["elevation.overlay.y"] = "8";
        tokens["elevation.overlay.blur"] = "24";
        tokens["elevation.overlay.opacity"] = dark ? "0.6" : "0.16";

        tokens["font.family.heading"] = "Space Grotesk";
        tokens["font.size.caption"] = "11";
        tokens["font.size.label"] = "12";
        tokens["font.size.heading"] = "16";
        tokens["font.size.title"] = "22";
        tokens["font.size.display"] = "28";
        tokens["font.size.mono"] = "13";
        tokens["space.xl"] = "24";
        tokens["space.xxl"] = "32";
        tokens["radius.lg"] = "14";
        tokens["layout.row.height"] = "32";
        tokens["layout.listrow.height"] = "44";
        tokens["layout.tabstrip.height"] = "40";
        tokens["layout.statusbar.height"] = "28";
    }

    private static bool Text(string foreground, string background) =>
        ThemeValidator.ContrastRatio(foreground, background) >= ThemeTokens.MinimumContrastRatio;

    private static bool Graphic(string foreground, string background) =>
        ThemeValidator.ContrastRatio(foreground, background) >= ThemeTokens.MinimumGraphicContrastRatio;

    /// <summary>
    /// The strongest mix of <paramref name="from"/> toward <paramref name="toward"/>, from <paramref name="amount"/> down to none,
    /// that passes <paramref name="ok"/>; <paramref name="fallback"/> (default: <paramref name="from"/> itself) if none does.
    /// </summary>
    private static string Lowest(string from, string toward, double amount, Func<string, bool> ok, string? fallback = null)
    {
        for (int step = _searchSteps; step > 0; step--)
        {
            string candidate = Mix(from, toward, amount * step / _searchSteps);
            if (ok(candidate))
            {
                return candidate;
            }
        }

        return fallback ?? from;
    }

    /// <summary>The weakest mix of <paramref name="from"/> toward <paramref name="toward"/>, from <paramref name="amount"/> up to all of it, that passes.</summary>
    private static string Rising(string from, string toward, double amount, Func<string, bool> ok)
    {
        for (int step = 0; step <= _searchSteps; step++)
        {
            string candidate = Mix(from, toward, amount + ((1.0 - amount) * step / _searchSteps));
            if (ok(candidate))
            {
                return candidate;
            }
        }

        return toward;
    }

    /// <summary>Linear sRGB mix of two colours' opaque parts as #RRGGBB: 0 gives <paramref name="from"/>, 1 gives <paramref name="toward"/>.</summary>
    internal static string Mix(string from, string toward, double amount)
    {
        int Channel(int offset)
        {
            double a = int.Parse(from.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            double b = int.Parse(toward.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return (int)Math.Round(a + ((b - a) * amount), MidpointRounding.AwayFromZero);
        }

        return string.Create(CultureInfo.InvariantCulture, $"#{Channel(1):X2}{Channel(3):X2}{Channel(5):X2}");
    }

    /// <summary>sRGB chroma (largest channel minus smallest), enough to prefer a coloured candidate over a near-grey one.</summary>
    private static int Chroma(string colour)
    {
        int r = int.Parse(colour.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int g = int.Parse(colour.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int b = int.Parse(colour.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
    }

    private static string Opaque(string colour) => colour.Length == 9 ? colour[..7] : colour;

    /// <summary>A #RRGGBBAA colour composited over <paramref name="backdrop"/> as #RRGGBB; an opaque colour unchanged.</summary>
    private static string Flatten(string colour, string backdrop) => colour.Length == 9
        ? ThemeValidator.Composite(colour, int.Parse(colour.AsSpan(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0, backdrop)
        : colour;

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
