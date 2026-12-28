using System.Globalization;
using System.Text;

namespace Bazaar.Client.Theme;

/// <summary>
/// One Avalonia resource a theme token becomes. <see cref="Key"/> is "Bazaar." plus the token name; <see cref="Value"/> is the
/// canonical value in the form Avalonia reads: a colour as #AARRGGBB or #RRGGBB, a flag as True or False, a duration in milliseconds.
/// A colour entry also implies a SolidColorBrush under <see cref="BrushKey"/>.
/// </summary>
/// <remarks>
/// An alias entry (<see cref="Alias"/> set) repeats a colour token under one of the doc 93 phone names: its brush key is "Bazaar."
/// plus the alias (<c>Bazaar.Strip.Surface</c>, as doc 93 and the phone code name it) and its colour key adds ".Color".
/// </remarks>
public sealed record AvaloniaThemeEntry(string Token, TokenKind Kind, string Value)
{
    /// <summary>The doc 93 alias name this entry installs (such as <c>Strip.Surface</c>), or null for the token's own entry.</summary>
    public string? Alias { get; init; }

    /// <summary>The resource key: "Bazaar." plus the token name; for an alias, "Bazaar." plus the alias plus ".Color".</summary>
    public string Key => Alias is null
        ? AvaloniaThemeGenerator.KeyPrefix + Token
        : AvaloniaThemeGenerator.KeyPrefix + Alias + AvaloniaThemeGenerator.AliasColourSuffix;

    /// <summary>
    /// The brush key for a colour ("Bazaar.brush." plus the token name; for an alias, "Bazaar." plus the alias), or null for any other
    /// kind.
    /// </summary>
    public string? BrushKey => Kind != TokenKind.Colour ? null
        : Alias is null ? AvaloniaThemeGenerator.BrushPrefix + Token
        : AvaloniaThemeGenerator.KeyPrefix + Alias;
}

/// <summary>A doc 93 phone colour name and the shared semantic colour token it stands for (doc 101 section 6.1).</summary>
/// <param name="Name">The alias without the "Bazaar." prefix, such as <c>Strip.Surface</c>.</param>
/// <param name="Token">The colour token it repeats, such as <c>material.tint</c>.</param>
public sealed record AvaloniaThemeAlias(string Name, string Token)
{
    /// <summary>The brush resource key the phone code binds: "Bazaar." plus <see cref="Name"/>.</summary>
    public string BrushKey => AvaloniaThemeGenerator.KeyPrefix + Name;
}

/// <summary>
/// Emits an Avalonia ResourceDictionary from a validated theme. <see cref="Entries"/> is the single description of the keys and
/// values; <see cref="Generate"/> writes it as XAML text, and the client's theme applier builds a live dictionary from the same
/// entries. Pure string output: no Avalonia types. Keys are "Bazaar." plus the token name. Colours get a Color and a
/// SolidColorBrush (brush key "Bazaar.brush." plus the name). Input is validated, so values contain no XML-special characters and
/// need no escaping.
/// </summary>
public static class AvaloniaThemeGenerator
{
    /// <summary>Prefix of every token resource key.</summary>
    public const string KeyPrefix = "Bazaar.";

    /// <summary>Prefix of the SolidColorBrush key each colour token also gets.</summary>
    public const string BrushPrefix = "Bazaar.brush.";

    /// <summary>Suffix of an alias's Color key; the alias name alone holds its brush.</summary>
    public const string AliasColourSuffix = ".Color";

    /// <summary>
    /// The colour names doc 93 gives the phone chrome (<c>Bazaar.Strip.*</c>, <c>Bazaar.Coach.*</c>, <c>Bazaar.Accent</c>), installed as
    /// aliases of the shared tokens so a theme needs only one set of values and a theme switch moves both (doc 101 section 6.1). The
    /// strip surface is the material tint: the strip is translucent chrome (doc 93 Materials), drawn at <c>material.opacity</c> or, when
    /// transparency is reduced, on <c>material.fallback.chrome</c>.
    /// </summary>
    public static IReadOnlyList<AvaloniaThemeAlias> Aliases { get; } =
    [
        new("Strip.Surface", "material.tint"),
        new("Strip.Text", "color.text.primary"),
        new("Strip.TextMuted", "color.text.secondary"),
        new("Accent", "color.accent.default"),
        new("Coach.Surface", "color.surface.overlay"),
        new("Coach.Text", "color.text.primary"),
        new("Coach.Scrim", "color.background.base"),
    ];

    /// <summary>
    /// The resources a theme becomes: one per required token, in <see cref="ThemeTokens.Required"/> order, then one per
    /// <see cref="Aliases"/> entry with its token's colour. A theme missing a required token was not validated and throws
    /// <see cref="KeyNotFoundException"/>.
    /// </summary>
    public static IReadOnlyList<AvaloniaThemeEntry> Entries(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var entries = new List<AvaloniaThemeEntry>(ThemeTokens.Required.Count + Aliases.Count);
        foreach (TokenSpec spec in ThemeTokens.Required)
        {
            string value = theme.Tokens[spec.Name];
            entries.Add(new AvaloniaThemeEntry(spec.Name, spec.Kind, spec.Kind switch
            {
                TokenKind.Colour => AvaloniaColour(value),
                TokenKind.Flag => value == "true" ? "True" : "False",
                _ => value,
            }));
        }

        foreach (AvaloniaThemeAlias alias in Aliases)
        {
            entries.Add(new AvaloniaThemeEntry(alias.Token, TokenKind.Colour, AvaloniaColour(theme.Tokens[alias.Token])) { Alias = alias.Name });
        }

        return entries;
    }

    public static string Generate(ThemeDefinition theme)
    {
        var sb = new StringBuilder();
        sb.Append("<ResourceDictionary xmlns=\"https://github.com/avaloniaui\"\n");
        sb.Append("                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n");
        sb.Append("  <!-- Generated from a Bazaar theme (schemaVersion ")
            .Append(theme.SchemaVersion.ToString(CultureInfo.InvariantCulture))
            .Append(", base ")
            .Append(theme.Base == ThemeBase.Dark ? "dark" : "light")
            .Append("). Do not edit; regenerate from the theme file. -->\n");

        foreach (AvaloniaThemeEntry entry in Entries(theme))
        {
            switch (entry.Kind)
            {
                case TokenKind.Colour:
                    sb.Append("  <Color x:Key=\"").Append(entry.Key).Append("\">").Append(entry.Value).Append("</Color>\n");
                    sb.Append("  <SolidColorBrush x:Key=\"").Append(entry.BrushKey)
                        .Append("\" Color=\"{StaticResource ").Append(entry.Key).Append("}\" />\n");
                    break;
                case TokenKind.FontFamily:
                    sb.Append("  <FontFamily x:Key=\"").Append(entry.Key).Append("\">").Append(entry.Value).Append("</FontFamily>\n");
                    break;
                case TokenKind.Length:
                case TokenKind.Number:
                case TokenKind.Duration: // milliseconds
                    sb.Append("  <x:Double x:Key=\"").Append(entry.Key).Append("\">").Append(entry.Value).Append("</x:Double>\n");
                    break;
                case TokenKind.Choice:
                    sb.Append("  <x:String x:Key=\"").Append(entry.Key).Append("\">").Append(entry.Value).Append("</x:String>\n");
                    break;
                case TokenKind.Flag:
                    sb.Append("  <x:Boolean x:Key=\"").Append(entry.Key).Append("\">").Append(entry.Value).Append("</x:Boolean>\n");
                    break;
            }
        }

        sb.Append("</ResourceDictionary>\n");
        return sb.ToString();
    }

    /// <summary>
    /// Theme colours are #RRGGBB or #RRGGBBAA (alpha last, as in CSS and Monaco). Avalonia's Color.Parse reads
    /// #AARRGGBB, so the alpha pair moves to the front. Opaque #RRGGBB is already valid for Avalonia.
    /// </summary>
    public static string AvaloniaColour(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length == 9 ? string.Concat("#", value.AsSpan(7, 2), value.AsSpan(1, 6)) : value;
    }
}
