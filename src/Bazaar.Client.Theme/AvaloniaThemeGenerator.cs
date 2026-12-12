using System.Globalization;
using System.Text;

namespace Bazaar.Client.Theme;

/// <summary>
/// One Avalonia resource a theme token becomes. <see cref="Key"/> is "Bazaar." plus the token name; <see cref="Value"/> is the
/// canonical value in the form Avalonia reads: a colour as #AARRGGBB or #RRGGBB, a flag as True or False, a duration in milliseconds.
/// A colour entry also implies a SolidColorBrush under <see cref="BrushKey"/>.
/// </summary>
public sealed record AvaloniaThemeEntry(string Token, TokenKind Kind, string Value)
{
    /// <summary>The resource key: "Bazaar." plus the token name.</summary>
    public string Key => AvaloniaThemeGenerator.KeyPrefix + Token;

    /// <summary>The brush key for a colour ("Bazaar.brush." plus the token name), or null for any other kind.</summary>
    public string? BrushKey => Kind == TokenKind.Colour ? AvaloniaThemeGenerator.BrushPrefix + Token : null;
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

    /// <summary>
    /// The resources a theme becomes, one per required token, in <see cref="ThemeTokens.Required"/> order. A theme missing a
    /// required token was not validated and throws <see cref="KeyNotFoundException"/>.
    /// </summary>
    public static IReadOnlyList<AvaloniaThemeEntry> Entries(ThemeDefinition theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var entries = new List<AvaloniaThemeEntry>(ThemeTokens.Required.Count);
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
