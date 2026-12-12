using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Bazaar.Client.Fonts.Avalonia.Tests;

public class BazaarFontsTests
{
    [AvaloniaTheory]
    [InlineData("Inter", 400, "Inter", FontWeight.Normal)]
    [InlineData("Inter", 500, "Inter Medium", FontWeight.Medium)]
    [InlineData("Inter", 600, "Inter SemiBold", FontWeight.SemiBold)]
    [InlineData("Inter", 700, "Inter", FontWeight.Bold)]
    [InlineData("Space Grotesk", 500, "Space Grotesk Medium", FontWeight.Medium)]
    [InlineData("Space Grotesk", 700, "Space Grotesk", FontWeight.Bold)]
    [InlineData("JetBrains Mono", 400, "JetBrains Mono", FontWeight.Normal)]
    [InlineData("JetBrains Mono", 500, "JetBrains Mono Medium", FontWeight.Medium)]
    [InlineData("JetBrains Mono", 700, "JetBrains Mono", FontWeight.Bold)]
    public void Bundled_family_and_weight_resolve_to_the_embedded_file(string family, int weight, string expectedFile, FontWeight expectedWeight)
    {
        var typeface = new Typeface(BazaarFonts.Resolve(family), FontStyle.Normal, (FontWeight)weight);

        Assert.True(FontManager.Current.TryGetGlyphTypeface(typeface, out var glyphTypeface));
        Assert.Equal(expectedFile, glyphTypeface.FamilyName);
        Assert.Equal(expectedWeight, glyphTypeface.Weight);
    }

    [Theory]
    [InlineData("Inter", "Inter")]
    [InlineData("Space Grotesk", "Space Grotesk")]
    [InlineData("JetBrains Mono", "JetBrains Mono")]
    [InlineData("inter", "Inter")]
    [InlineData("SPACE GROTESK", "Space Grotesk")]
    [InlineData(" JetBrains Mono ", "JetBrains Mono")]
    public void Bundled_names_resolve_to_the_embedded_collection(string requested, string canonical)
    {
        var family = BazaarFonts.Resolve(requested);

        Assert.Equal(BazaarFonts.CollectionKey, family.Key?.Source);
        Assert.Equal(canonical, family.Name);
    }

    [Theory]
    [InlineData("Cascadia Code")]
    [InlineData("Segoe UI")]
    public void Unknown_names_pass_through_unchanged(string name)
    {
        var family = BazaarFonts.Resolve(name);

        Assert.Equal(name, family.Name);
        Assert.NotEqual(BazaarFonts.CollectionKey, family.Key?.Source);
    }

    [Fact]
    public void Blank_name_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => BazaarFonts.Resolve(" "));
    }
}
