using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;

namespace Bazaar.Client.Motion.Avalonia.Tests;

/// <summary>The shared token building blocks (docs/design/93 "Type, spacing and shape", work package 7; doc 101 section 6): they follow the theme live.</summary>
public class ThemeVisualsTests
{
    private static Window Host(Control content, ResourceDictionary tokens)
    {
        var window = new Window { Width = 400, Height = 300, Content = content };
        window.Resources.MergedDictionaries.Add(tokens);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static ResourceDictionary Tokens(Color accent, Color onAccent) => new()
    {
        ["Bazaar.brush.color.accent.default"] = new SolidColorBrush(accent),
        ["Bazaar.brush.color.accent.hover"] = new SolidColorBrush(Colors.SkyBlue),
        ["Bazaar.brush.color.accent.pressed"] = new SolidColorBrush(Colors.SteelBlue),
        ["Bazaar.brush.color.text.on.accent"] = new SolidColorBrush(onAccent),
        ["Bazaar.brush.color.text.secondary"] = new SolidColorBrush(Colors.Gray),
        ["Bazaar.brush.color.surface.raised"] = new SolidColorBrush(Colors.DimGray),
        ["Bazaar.brush.color.border.default"] = new SolidColorBrush(Colors.DarkGray),
        ["Bazaar.radius.sm"] = 6.0,
        ["Bazaar.radius.md"] = 10.0,
        ["Bazaar.space.sm"] = 8.0,
        ["Bazaar.space.lg"] = 16.0,
        ["Bazaar.font.size.small"] = 12.0,
        ["Bazaar.font.size.label"] = 12.0,
    };

    [AvaloniaFact]
    public void The_primary_button_takes_the_accent_steps_in_every_state_and_follows_a_theme_switch()
    {
        var button = ThemeVisuals.Primary(new Button { Content = "Send" });
        var window = Host(button, Tokens(Colors.LightBlue, Colors.Black));

        Assert.Contains("primary", button.Classes);
        Assert.Equal(Colors.LightBlue, ((ISolidColorBrush)button.Resources["ButtonBackground"]!).Color);
        Assert.Equal(Colors.SkyBlue, ((ISolidColorBrush)button.Resources["ButtonBackgroundPointerOver"]!).Color);
        Assert.Equal(Colors.SteelBlue, ((ISolidColorBrush)button.Resources["ButtonBackgroundPressed"]!).Color);
        foreach (var key in new[] { "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed" })
        {
            Assert.Equal(Colors.Black, ((ISolidColorBrush)button.Resources[key]!).Color);
        }

        Assert.Equal(new global::Avalonia.CornerRadius(6), button.CornerRadius);
        Assert.Equal(new global::Avalonia.Thickness(16, 8), button.Padding);

        // A theme switch replaces the token dictionary; the button repaints without being rebuilt (and without a resource loop).
        window.Resources.MergedDictionaries.Clear();
        window.Resources.MergedDictionaries.Add(Tokens(Colors.DarkBlue, Colors.White));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Colors.DarkBlue, ((ISolidColorBrush)button.Resources["ButtonBackground"]!).Color);
        Assert.Equal(Colors.White, ((ISolidColorBrush)button.Resources["ButtonForegroundPressed"]!).Color);
        window.Close();
    }

    [AvaloniaFact]
    public void Labels_and_muted_text_use_the_secondary_colour_and_the_small_size()
    {
        var label = ThemeVisuals.Label("Awaiting you");
        Assert.Equal("Awaiting you", label.Text);
        var muted = ThemeVisuals.Muted("No cards", small: true);
        var window = Host(new StackPanel { Children = { label, muted } }, Tokens(Colors.LightBlue, Colors.Black));

        Assert.Equal(Colors.Gray, ((ISolidColorBrush)label.Foreground!).Color);
        Assert.Equal(12, label.FontSize);
        Assert.Equal(Colors.Gray, ((ISolidColorBrush)muted.Foreground!).Color);
        Assert.Equal(12, muted.FontSize);
        window.Close();
    }

    [AvaloniaFact]
    public void A_tile_is_a_raised_card_with_the_hairline_card_radius_and_padding()
    {
        var tile = ThemeVisuals.Tile(new TextBlock { Text = "x" });
        var window = Host(tile, Tokens(Colors.LightBlue, Colors.Black));

        Assert.Equal(Colors.DimGray, ((ISolidColorBrush)tile.Background!).Color);
        Assert.Equal(Colors.DarkGray, ((ISolidColorBrush)tile.BorderBrush!).Color);
        Assert.Equal(new global::Avalonia.Thickness(1), tile.BorderThickness);
        Assert.Equal(new global::Avalonia.CornerRadius(10), tile.CornerRadius);
        Assert.Equal(new global::Avalonia.Thickness(16), tile.Padding);
        window.Close();
    }
}
