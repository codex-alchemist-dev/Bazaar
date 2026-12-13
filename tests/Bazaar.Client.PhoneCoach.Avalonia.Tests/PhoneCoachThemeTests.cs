using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Bazaar.Client.PhoneCoach.Avalonia.Tests;

/// <summary>
/// The strip, the peek and the coach bind to the theme's real token brushes through the doc 93 alias keys (doc 101 sections 2 and
/// 6.1), so they follow the running theme and a live switch instead of falling back to fixed system colours.
/// </summary>
public class PhoneCoachThemeTests
{
    private static readonly string[] _names = ["General", "Kanban", "Review"];

    private static IBrush Token(string key) => (IBrush)Application.Current!.FindResource(key)!;

    private static double Number(string key) => (double)Application.Current!.FindResource(key)!;

    // The strip is translucent chrome (doc 93 Materials, doc 101 section 6.1): the Strip.Surface alias colour at the material opacity.
    private static void AssertStripMaterial(ChatNameStrip strip)
    {
        var brush = Assert.IsType<ISolidColorBrush>(strip.Background, exactMatch: false);
        Assert.Equal(((ISolidColorBrush)Token(PhoneCoachOptions.StripSurfaceToken)).Color, brush.Color);
        Assert.Equal(((ISolidColorBrush)Token("Bazaar.brush.material.tint")).Color, brush.Color);
        Assert.Equal(Number("Bazaar.material.opacity"), brush.Opacity);
    }

    [AvaloniaFact]
    public void Strip_takes_the_material_and_the_strip_aliases_and_follows_a_theme_switch()
    {
        ThemedFrames.Apply("void");
        var strip = new ChatNameStrip();
        var window = new Window { Content = strip, Width = 412, Height = 200 };
        window.Show();
        strip.Update(ChatStrip.From(_names, 1));

        AssertStripMaterial(strip);
        Assert.Same(Token(PhoneCoachOptions.StripTextToken), ((TextBlock)strip.NameButtons[1].Content!).Foreground);
        Assert.Same(Token(PhoneCoachOptions.StripMutedToken), ((TextBlock)strip.NameButtons[0].Content!).Foreground);
        Assert.Equal(((ISolidColorBrush)Token("Bazaar.brush.color.text.primary")).Color, ((ISolidColorBrush)Token(PhoneCoachOptions.StripTextToken)).Color);

        ThemedFrames.Apply("paper");
        AssertStripMaterial(strip);
        Assert.Same(Token(PhoneCoachOptions.StripTextToken), ((TextBlock)strip.NameButtons[1].Content!).Foreground);
        window.Close();
    }

    [AvaloniaFact]
    public void Strip_names_are_48_dp_targets_in_the_phone_body_type()
    {
        ThemedFrames.Apply("graphite");
        var strip = new ChatNameStrip();
        var window = new Window { Content = strip, Width = 412, Height = 200 };
        window.Show();
        strip.Update(ChatStrip.From(_names, 1));
        window.UpdateLayout();

        Assert.True(strip.Bounds.Height >= 48);
        Assert.All(strip.NameButtons, b =>
        {
            Assert.True(b.Bounds.Height >= 48 && b.Bounds.Width >= 48, $"{b.Bounds.Width}x{b.Bounds.Height}");
            var label = (TextBlock)b.Content!;
            Assert.Equal(Number("Bazaar.font.size.phone.body"), label.FontSize);
        });
        window.Close();
    }

    [AvaloniaFact]
    public void Every_colour_key_is_a_brush_the_bundled_themes_define()
    {
        ThemedFrames.Apply("void");
        string[] keys =
        [
            PhoneCoachOptions.StripSurfaceToken, PhoneCoachOptions.StripTextToken, PhoneCoachOptions.StripMutedToken,
            PhoneCoachOptions.AccentToken, PhoneCoachOptions.CoachSurfaceToken, PhoneCoachOptions.CoachTextToken,
            PhoneCoachOptions.CoachScrimToken,
        ];

        Assert.All(keys, key => Assert.IsAssignableFrom<IBrush>(Application.Current!.FindResource(key)));
        Assert.IsType<double>(Application.Current!.FindResource(PhoneCoachOptions.ScrimOpacityToken));
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Strip_renders_at_phone_width_in_the_bundled_themes(string theme)
    {
        ThemedFrames.Apply(theme);
        var strip = new ChatNameStrip();
        var peek = new PeekEdges();
        var screen = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { strip, peek } };
        Grid.SetRow(peek, 1);
        screen.Bind(Panel.BackgroundProperty, screen.GetResourceObservable("Bazaar.brush.color.background.base"));
        ThemedFrames.Save(screen, $"phone-strip-{theme}", 412, 240, () =>
        {
            strip.Update(ChatStrip.From(_names, 1));
            peek.Update(ChatStrip.From(_names, 1));
        });
    }
}
