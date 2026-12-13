using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Bazaar.Client.PhoneCoach.Avalonia.Tests;

/// <summary>
/// The strip, the peek and the coach bind to the theme's real token brushes (doc 101 section 2), so they follow the running theme
/// and a live switch instead of falling back to fixed system colours.
/// </summary>
public class PhoneCoachThemeTests
{
    private static readonly string[] _names = ["General", "Kanban", "Review"];

    private static IBrush Token(string key) => (IBrush)Application.Current!.FindResource(key)!;

    [AvaloniaFact]
    public void Strip_takes_the_surface_and_text_tokens_and_follows_a_theme_switch()
    {
        ThemedFrames.Apply("void");
        var strip = new ChatNameStrip();
        var window = new Window { Content = strip, Width = 412, Height = 200 };
        window.Show();
        strip.Update(ChatStrip.From(_names, 1));

        Assert.Same(Token("Bazaar.brush.color.background.surface"), strip.Background);
        Assert.Same(Token("Bazaar.brush.color.text.primary"), ((TextBlock)strip.NameButtons[1].Content!).Foreground);
        Assert.Same(Token("Bazaar.brush.color.text.secondary"), ((TextBlock)strip.NameButtons[0].Content!).Foreground);

        ThemedFrames.Apply("paper");
        Assert.Same(Token("Bazaar.brush.color.background.surface"), strip.Background);
        Assert.Same(Token("Bazaar.brush.color.text.primary"), ((TextBlock)strip.NameButtons[1].Content!).Foreground);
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
