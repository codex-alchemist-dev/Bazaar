using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Bazaar.Client.Theme.Avalonia.Tests;

/// <summary>
/// Doc 101 section 6.1: the doc 93 phone colour keys (<c>Bazaar.Strip.*</c>, <c>Bazaar.Coach.*</c>, <c>Bazaar.Accent</c>) are installed as
/// aliases of the shared semantic tokens, so they resolve to the same colour in every bundled theme and follow a live switch. The phone
/// type scale (schemaVersion 4) resolves as doubles.
/// </summary>
public class PhoneAliasTests
{
    private static Color BrushColour(object? brush) => Assert.IsType<ISolidColorBrush>(brush, exactMatch: false).Color;

    private static object Lookup(string key)
    {
        var app = Application.Current!;
        Assert.True(app.TryGetResource(key, app.ActualThemeVariant, out var value), $"{key} missing");
        return value!;
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void Each_alias_is_a_brush_of_its_semantic_tokens_colour(string name)
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load(name));

        foreach (var alias in AvaloniaThemeGenerator.Aliases)
        {
            var token = (Color)Lookup(AvaloniaThemeGenerator.KeyPrefix + alias.Token);
            Assert.Equal(token, BrushColour(Lookup(alias.BrushKey)));
            Assert.Equal(token, (Color)Lookup(alias.BrushKey + AvaloniaThemeGenerator.AliasColourSuffix));
        }

        Assert.Equal(
            BrushColour(Lookup("Bazaar.brush.color.text.primary")),
            BrushColour(Lookup("Bazaar.Strip.Text")));
        Assert.Equal(
            BrushColour(Lookup("Bazaar.brush.color.accent.default")),
            BrushColour(Lookup("Bazaar.Accent")));
    }

    [AvaloniaFact]
    public void A_bound_alias_follows_a_live_theme_switch()
    {
        var app = Application.Current!;
        ThemeApplier.Apply(app, BundledThemes.Load("void"));
        var strip = new Border();
        var label = new TextBlock();
        strip.Bind(Border.BackgroundProperty, strip.GetResourceObservable("Bazaar.Strip.Surface"));
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("Bazaar.Coach.Text"));
        var window = new Window { Content = new StackPanel { Children = { strip, label } } };
        window.Show();

        var voidTheme = BundledThemes.Load("void");
        Assert.Equal(Color.Parse(voidTheme.Tokens["material.tint"]), BrushColour(strip.Background));
        Assert.Equal(Color.Parse(voidTheme.Tokens["color.text.primary"]), BrushColour(label.Foreground));

        ThemeApplier.Apply(app, BundledThemes.Load("paper"));

        var paper = BundledThemes.Load("paper");
        Assert.Equal(Color.Parse(paper.Tokens["material.tint"]), BrushColour(strip.Background));
        Assert.Equal(Color.Parse(paper.Tokens["color.text.primary"]), BrushColour(label.Foreground));
        window.Close();
    }

    [AvaloniaFact]
    public void The_phone_type_scale_resolves()
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("graphite"));

        Assert.Equal(15.0, Lookup("Bazaar.font.size.phone.body"));
        Assert.Equal(12.0, Lookup("Bazaar.font.size.phone.small"));
        Assert.Equal(18.0, Lookup("Bazaar.font.size.phone.heading"));
        Assert.Equal(22.0, Lookup("Bazaar.font.size.phone.title"));
        Assert.Equal(22.0, Lookup("Bazaar.font.lineheight.phone.body"));
    }
}
