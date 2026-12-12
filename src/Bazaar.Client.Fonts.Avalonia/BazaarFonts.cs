using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Bazaar.Client.Fonts;

/// <summary>
/// The fonts Bazaar ships in every head (doc 93 section 3): Inter for body and UI text, Space Grotesk for headings and
/// JetBrains Mono for code and cost chips. The files are embedded, so the look does not depend on what the OS has installed.
/// </summary>
public static class BazaarFonts
{
    /// <summary>Theme family name for body and UI text.</summary>
    public const string Inter = "Inter";

    /// <summary>Theme family name for headings.</summary>
    public const string SpaceGrotesk = "Space Grotesk";

    /// <summary>Theme family name for code and cost chips.</summary>
    public const string JetBrainsMono = "JetBrains Mono";

    /// <summary>The key of the embedded collection; a family URI reads <c>fonts:Bazaar#Inter</c>.</summary>
    public static readonly Uri CollectionKey = new("fonts:Bazaar");

    /// <summary>Where the embedded font files are served from (the Assets/Fonts folder of this assembly).</summary>
    public static readonly Uri AssetBase = new("avares://Bazaar.Client.Fonts.Avalonia/Assets/Fonts");

    /// <summary>
    /// Turns a theme family name into a font family. The three bundled names resolve to the embedded files; any other name
    /// passes through unchanged, so imported themes keep working and fall back to what the OS has. A bundled family also lists
    /// its plain name as a fallback: an app that never called <see cref="WithBazaarFonts"/> (a headless test, a new head) gets
    /// the OS font or the default instead of a text-layout exception.
    /// </summary>
    public static FontFamily Resolve(string familyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(familyName);
        var bundled = Bundled(familyName);
        return bundled is null ? new FontFamily(familyName) : new FontFamily($"{CollectionKey}#{bundled}, {bundled}");
    }

    /// <summary>
    /// Registers the embedded collection and makes Inter the default family. Call it in every head's AppBuilder chain. It sets
    /// <see cref="FontManagerOptions"/> for the whole chain, so call it after any other font options.
    /// </summary>
    public static AppBuilder WithBazaarFonts(this AppBuilder builder) =>
        builder
            .ConfigureFonts(manager => manager.AddFontCollection(new EmbeddedFontCollection(CollectionKey, AssetBase)))
            .With(new FontManagerOptions { DefaultFamilyName = $"{CollectionKey}#{Inter}" });

    // The canonical name for a bundled family, or null for any other name.
    private static string? Bundled(string familyName) =>
        familyName.Trim() switch
        {
            var name when string.Equals(name, Inter, StringComparison.OrdinalIgnoreCase) => Inter,
            var name when string.Equals(name, SpaceGrotesk, StringComparison.OrdinalIgnoreCase) => SpaceGrotesk,
            var name when string.Equals(name, JetBrainsMono, StringComparison.OrdinalIgnoreCase) => JetBrainsMono,
            _ => null,
        };
}
