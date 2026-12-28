using System.Globalization;

namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// The schemaVersion 3 tokens of the desktop design language (doc 100 section 4, doc 93 Theme file additions), the schemaVersion 4
/// phone type scale (doc 101 section 6.1), and how each is derived from older tokens when a theme does not carry it. The applier fills every missing one, so a key such as
/// <c>Bazaar.brush.color.surface.raised</c> always resolves, whichever schema version the loaded theme file was written for.
/// Derivations only use tokens every schemaVersion 2 theme holds, or tokens earlier in <see cref="All"/>.
/// </summary>
public static class ThemeTokenFallbacks
{
    /// <summary>One derivable token: its name, its kind, and the rule that computes it from the tokens resolved so far.</summary>
    public sealed record Fallback(string Name, TokenKind Kind, Func<FallbackContext, string> Derive);

    /// <summary>Read access to the tokens resolved so far, plus whether the theme is dark.</summary>
    public sealed class FallbackContext
    {
        private readonly Dictionary<string, string> _tokens;

        internal FallbackContext(Dictionary<string, string> tokens, bool dark)
        {
            _tokens = tokens;
            IsDark = dark;
        }

        /// <summary>True when the theme's base background is dark (the Fluent Dark variant applies).</summary>
        public bool IsDark { get; }

        /// <summary>The canonical value of a resolved token.</summary>
        public string this[string token] => _tokens[token];

        internal TokenColour Colour(string token) => TokenColour.Parse(_tokens[token]);
    }

    /// <summary>Every derivable token, in dependency order.</summary>
    public static IReadOnlyList<Fallback> All { get; } =
    [
        Colour("color.surface.sunken", c => c.IsDark ? c.Colour("color.background.base") : c.Colour("color.background.base").Mix(c.Colour("color.background.surface"), 0.5)),
        Colour("color.surface.raised", c => c.IsDark
            ? c.Colour("color.background.surface").Mix(c.Colour("color.text.primary"), 0.05)
            : c.Colour("color.background.surface").Mix(TokenColour.White, 0.75)),
        Colour("color.surface.overlay", c => c.Colour("material.fallback.sheet")),
        Colour("color.border.subtle", c => c.Colour("color.border.default").Mix(c.Colour("color.background.surface"), 0.45)),
        Colour("color.border.strong", c => c.Colour("color.border.default").Mix(c.Colour("color.text.primary"), c.IsDark ? 0.14 : 0.18)),
        Colour("color.text.muted", c => c.Colour("color.text.secondary")),
        Colour("color.text.disabled", c => c.Colour("color.text.secondary").Mix(c.Colour("color.background.surface"), 0.45)),
        // The failing fill is the danger hue; it is moved toward the primary text until it reads at 4.5:1 on the surface.
        Colour("color.text.danger", c => Readable(c.Colour("color.health.failing.background"), c.Colour("color.text.primary"), c.Colour("color.background.surface"))),
        Colour("color.text.on.accent", c =>
        {
            var accent = c.Colour("color.accent.default");
            return accent.ContrastWith(TokenColour.Black) >= accent.ContrastWith(TokenColour.White) ? TokenColour.Black : TokenColour.White;
        }),
        Colour("color.accent.hover", c => c.Colour("color.accent.default").Mix(c.Colour("color.text.primary"), 0.14)),
        Colour("color.accent.pressed", c => c.Colour("color.accent.default").Mix(c.Colour("color.background.base"), 0.18)),
        Colour("color.state.hover", c => c.Colour("color.background.surface").Mix(c.Colour("color.text.primary"), c.IsDark ? 0.06 : 0.05)),
        Colour("color.state.pressed", c => c.Colour("color.background.surface").Mix(c.Colour("color.text.primary"), c.IsDark ? 0.10 : 0.09)),
        Colour("color.state.selected", c => c.Colour("color.background.surface").Mix(c.Colour("color.text.primary"), c.IsDark ? 0.08 : 0.07)),
        Colour("color.accent.subtle", c => c.Colour("color.background.surface").Mix(c.Colour("color.accent.default"), c.IsDark ? 0.16 : 0.12)),
        Colour("color.focus.ring", c => c.Colour("color.accent.default")),
        Number("focus.ring.width", TokenKind.Length, _ => 2),
        Number("focus.ring.offset", TokenKind.Length, _ => 2),
        Number("elevation.raised.y", TokenKind.Length, _ => 1),
        Number("elevation.raised.blur", TokenKind.Length, _ => 3),
        Number("elevation.raised.opacity", TokenKind.Number, c => c.IsDark ? 0.5 : 0.08),
        Number("elevation.overlay.y", TokenKind.Length, _ => 8),
        Number("elevation.overlay.blur", TokenKind.Length, _ => 24),
        Number("elevation.overlay.opacity", TokenKind.Number, c => c.IsDark ? 0.6 : 0.16),
        new("font.family.heading", TokenKind.FontFamily, c => c["font.family.ui"]),
        Number("font.size.caption", TokenKind.Length, _ => 11),
        Number("font.size.label", TokenKind.Length, _ => 12),
        Number("font.size.heading", TokenKind.Length, _ => 16),
        Number("font.size.title", TokenKind.Length, _ => 22),
        Number("font.size.display", TokenKind.Length, _ => 28),
        Number("font.size.mono", TokenKind.Length, _ => 13),
        Number("space.xl", TokenKind.Length, _ => 24),
        Number("space.xxl", TokenKind.Length, _ => 32),
        Number("radius.lg", TokenKind.Length, _ => 18),
        Number("layout.row.height", TokenKind.Number, _ => 32),
        Number("layout.listrow.height", TokenKind.Number, _ => 44),
        Number("layout.tabstrip.height", TokenKind.Number, _ => 40),
        Number("layout.statusbar.height", TokenKind.Number, _ => 28),
        // The schemaVersion 4 phone type scale (doc 93: body 15/22 on phone, small 12, headings 22 and 18; doc 101 section 6.1).
        Number("font.size.phone.body", TokenKind.Number, _ => 15),
        Number("font.size.phone.small", TokenKind.Number, _ => 12),
        Number("font.size.phone.heading", TokenKind.Number, _ => 18),
        Number("font.size.phone.title", TokenKind.Number, _ => 22),
        Number("font.lineheight.phone.body", TokenKind.Number, _ => 22),
    ];

    /// <summary>
    /// The theme's tokens with every missing <see cref="All"/> token filled by its derivation. Tokens the theme carries are never
    /// changed.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Resolve(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var tokens = new Dictionary<string, string>(theme.Tokens, StringComparer.Ordinal);
        var context = new FallbackContext(tokens, ThemeApplier.IsDark(theme));
        foreach (var fallback in All)
        {
            if (!tokens.ContainsKey(fallback.Name))
            {
                tokens[fallback.Name] = fallback.Derive(context);
            }
        }

        return tokens;
    }

    // Mixes the colour toward the readable text colour in small steps until it reaches body-text contrast on the background.
    private static TokenColour Readable(TokenColour colour, TokenColour text, TokenColour background)
    {
        for (var step = 0; step <= 20; step++)
        {
            var candidate = colour.Mix(text, step / 20.0);
            if (candidate.ContrastWith(background) >= ThemeTokens.MinimumContrastRatio)
            {
                return candidate;
            }
        }

        return text;
    }

    private static Fallback Colour(string name, Func<FallbackContext, TokenColour> derive) =>
        new(name, TokenKind.Colour, c => derive(c).ToToken());

    private static Fallback Number(string name, TokenKind kind, Func<FallbackContext, double> derive) =>
        new(name, kind, c => derive(c).ToString("0.###", CultureInfo.InvariantCulture));
}
