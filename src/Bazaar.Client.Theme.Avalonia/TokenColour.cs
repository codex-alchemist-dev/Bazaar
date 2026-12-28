using System.Globalization;
using Avalonia.Media;

namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// A theme colour in its canonical token form (#RRGGBB or #RRGGBBAA, alpha last), with the small amount of arithmetic the applier
/// needs to derive state colours: a straight sRGB mix and the WCAG relative luminance.
/// </summary>
internal readonly record struct TokenColour(byte R, byte G, byte B, byte A)
{
    public static TokenColour Black { get; } = new(0, 0, 0, 255);

    public static TokenColour White { get; } = new(255, 255, 255, 255);

    /// <summary>Parses a canonical token colour.</summary>
    public static TokenColour Parse(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Length is not (7 or 9) || token[0] != '#')
        {
            throw new FormatException($"'{token}' is not a #RRGGBB or #RRGGBBAA colour.");
        }

        byte Pair(int index) => byte.Parse(token.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new TokenColour(Pair(1), Pair(3), Pair(5), token.Length == 9 ? Pair(7) : (byte)255);
    }

    /// <summary>The canonical token text: #RRGGBB when opaque, else #RRGGBBAA.</summary>
    public string ToToken() =>
        A == 255
            ? string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}")
            : string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}{A:X2}");

    public Color ToColor() => Color.FromArgb(A, R, G, B);

    /// <summary>Moves <paramref name="amount"/> (0 to 1) of the way from this colour to <paramref name="other"/>.</summary>
    public TokenColour Mix(TokenColour other, double amount)
    {
        amount = Math.Clamp(amount, 0.0, 1.0);
        byte Lerp(byte from, byte to) => (byte)Math.Round(from + ((to - from) * amount), MidpointRounding.AwayFromZero);
        return new TokenColour(Lerp(R, other.R), Lerp(G, other.G), Lerp(B, other.B), Lerp(A, other.A));
    }

    /// <summary>The same colour at <paramref name="alpha"/> (0 to 1) opacity.</summary>
    public TokenColour WithAlpha(double alpha) => this with { A = (byte)Math.Round(Math.Clamp(alpha, 0.0, 1.0) * 255) };

    /// <summary>WCAG 2.2 relative luminance (0 black to 1 white), alpha ignored.</summary>
    public double RelativeLuminance
    {
        get
        {
            static double Channel(byte value)
            {
                var c = value / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Channel(R)) + (0.7152 * Channel(G)) + (0.0722 * Channel(B));
        }
    }

    /// <summary>The WCAG contrast ratio between two opaque colours, 1 to 21.</summary>
    public double ContrastWith(TokenColour other)
    {
        var (light, dark) = RelativeLuminance >= other.RelativeLuminance ? (this, other) : (other, this);
        return (light.RelativeLuminance + 0.05) / (dark.RelativeLuminance + 0.05);
    }
}
