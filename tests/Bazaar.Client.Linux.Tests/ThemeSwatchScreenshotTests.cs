using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Bazaar.Client.Theme;

namespace Bazaar.Client.Linux.Tests;

/// <summary>
/// Renders a swatch board of the schemaVersion 3 semantic tokens for each bundled theme (surface ladder with every text role,
/// borders, accent states, state fills, focus ring, type scale), so a person can judge the palettes by eye. Frames are saved to
/// <c>BAZAAR_SCREENSHOT_DIR</c> when it is set; a blank frame fails the test.
/// </summary>
public class ThemeSwatchScreenshotTests
{
    private const string _directoryVariable = "BAZAAR_SCREENSHOT_DIR";

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void Swatch_board_renders_every_semantic_token(string name)
    {
        var app = Application.Current!;
        LinuxTheme.Apply(app, name, _ => { });
        var window = new Window { Width = 1120, Height = 720, Background = Brush(app, "color.background.base"), Content = Board(app, name) };
        window.Show();

        Save(window, "theme-swatch-" + name);
        window.Close();
    }

    private static StackPanel Board(Application app, string name)
    {
        var root = new StackPanel { Margin = new Thickness(Number(app, "space.xl")), Spacing = Number(app, "space.lg") };
        root.Children.Add(Label(app, BundledThemes.Load(name).Name + " - semantic tokens (schemaVersion 3)", "color.text.primary", "font.size.title", heading: true));

        var ladder = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Number(app, "space.md") };
        foreach (var surface in new[] { "color.surface.sunken", "color.background.base", "color.background.surface", "color.surface.raised", "color.surface.overlay" })
        {
            ladder.Children.Add(SurfacePanel(app, surface));
        }

        root.Children.Add(ladder);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Number(app, "space.md") };
        foreach (var border in new[] { "color.border.subtle", "color.border.default", "color.border.strong" })
        {
            controls.Children.Add(new Border
            {
                Width = 150,
                Height = Number(app, "layout.row.height"),
                Background = Brush(app, "color.background.surface"),
                BorderBrush = Brush(app, border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Number(app, "radius.sm")),
                Child = Centered(Label(app, border["color.".Length..], "color.text.secondary", "font.size.label")),
            });
        }

        controls.Children.Add(FocusSample(app));
        root.Children.Add(controls);

        var accents = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Number(app, "space.md") };
        accents.Children.Add(Chip(app, "color.accent.default", "color.text.on.accent", "accent"));
        accents.Children.Add(Chip(app, "color.accent.hover", "color.text.on.accent", "accent.hover"));
        accents.Children.Add(Chip(app, "color.accent.pressed", "color.text.on.accent", "accent.pressed"));
        accents.Children.Add(Chip(app, "color.accent.subtle", "color.text.primary", "accent.subtle"));
        accents.Children.Add(Chip(app, "color.state.hover", "color.text.primary", "state.hover"));
        accents.Children.Add(Chip(app, "color.state.pressed", "color.text.primary", "state.pressed"));
        accents.Children.Add(Chip(app, "color.state.selected", "color.text.primary", "state.selected"));
        root.Children.Add(new Border
        {
            Background = Brush(app, "color.background.surface"),
            Padding = new Thickness(Number(app, "space.md")),
            CornerRadius = new CornerRadius(Number(app, "radius.md")),
            Child = accents,
        });

        var type = new StackPanel { Spacing = Number(app, "space.xs") };
        type.Children.Add(Label(app, "Display 28 - Needs you", "color.text.primary", "font.size.display", heading: true));
        type.Children.Add(Label(app, "Heading 16 - Work loop", "color.text.primary", "font.size.heading", heading: true));
        type.Children.Add(Label(app, "Body 14 - Charles moved the sign-in card to Review.", "color.text.primary", "font.size.body"));
        type.Children.Add(Label(app, "LABEL 12 - SECONDARY", "color.text.secondary", "font.size.label"));
        type.Children.Add(Label(app, "Caption 11 - muted, 3 h ago", "color.text.muted", "font.size.caption"));
        var mono = Label(app, "mono 13 - gc_7f3a  $0.0042", "color.text.accent", "font.size.mono");
        mono.FontFamily = (FontFamily)Lookup(app, "font.family.mono");
        type.Children.Add(mono);
        root.Children.Add(type);
        return root;
    }

    private static Border SurfacePanel(Application app, string surface)
    {
        var texts = new StackPanel { Spacing = Number(app, "space.xs") };
        texts.Children.Add(Label(app, surface["color.".Length..], "color.text.primary", "font.size.heading", heading: true));
        texts.Children.Add(Label(app, "Primary text", "color.text.primary", "font.size.body"));
        texts.Children.Add(Label(app, "Secondary text", "color.text.secondary", "font.size.body"));
        texts.Children.Add(Label(app, "Muted caption", "color.text.muted", "font.size.caption"));
        texts.Children.Add(Label(app, "Danger: build failed", "color.text.danger", "font.size.body"));
        texts.Children.Add(Label(app, "Disabled", "color.text.disabled", "font.size.body"));
        texts.Children.Add(Label(app, "Accent link", "color.text.accent", "font.size.body"));
        var panel = new Border
        {
            Width = 196,
            Background = Brush(app, surface),
            BorderBrush = Brush(app, "color.border.subtle"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Number(app, "radius.md")),
            Padding = new Thickness(Number(app, "space.md")),
            Child = texts,
        };
        string? level = surface switch
        {
            "color.surface.raised" => "raised",
            "color.surface.overlay" => "overlay",
            _ => null,
        };
        if (level is not null)
        {
            var opacity = Number(app, $"elevation.{level}.opacity");
            panel.BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetY = Number(app, $"elevation.{level}.y"),
                Blur = Number(app, $"elevation.{level}.blur"),
                Color = Color.FromArgb((byte)Math.Round(opacity * 255), 0, 0, 0),
            });
        }

        return panel;
    }

    private static Border FocusSample(Application app)
    {
        var width = Number(app, "focus.ring.width");
        var offset = Number(app, "focus.ring.offset");
        var control = new Border
        {
            Width = 150,
            Height = Number(app, "layout.row.height"),
            Background = Brush(app, "color.surface.raised"),
            BorderBrush = Brush(app, "color.border.strong"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Number(app, "radius.sm")),
            Child = Centered(Label(app, "focused input", "color.text.primary", "font.size.label")),
        };
        return new Border
        {
            BorderBrush = Brush(app, "color.focus.ring"),
            BorderThickness = new Thickness(width),
            CornerRadius = new CornerRadius(Number(app, "radius.sm") + offset + width),
            Padding = new Thickness(offset),
            Child = control,
        };
    }

    private static Border Chip(Application app, string fill, string text, string label) => new()
    {
        Background = Brush(app, fill),
        CornerRadius = new CornerRadius(Number(app, "radius.sm")),
        Padding = new Thickness(Number(app, "space.md"), Number(app, "space.sm")),
        Child = Label(app, label, text, "font.size.label"),
    };

    private static Control Centered(Control child)
    {
        child.HorizontalAlignment = HorizontalAlignment.Center;
        child.VerticalAlignment = VerticalAlignment.Center;
        return child;
    }

    private static TextBlock Label(Application app, string text, string colour, string size, bool heading = false) => new()
    {
        Text = text,
        Foreground = Brush(app, colour),
        FontSize = Number(app, size),
        FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal,
        FontFamily = (FontFamily)Lookup(app, heading ? "font.family.heading" : "font.family.ui"),
    };

    private static SolidColorBrush Brush(Application app, string token) => Assert.IsType<SolidColorBrush>(Lookup(app, "brush." + token));

    private static double Number(Application app, string token) => Assert.IsType<double>(Lookup(app, token));

    private static object Lookup(Application app, string token)
    {
        var key = "Bazaar." + token;
        Assert.True(app.TryGetResource(key, null, out var value), $"{key} missing");
        return value!;
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable(_directoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    private static void AssertNotBlank(WriteableBitmap bitmap, string name)
    {
        var colours = new HashSet<int>();
        using var locked = bitmap.Lock();
        for (var y = 0; y < locked.Size.Height; y += 3)
        {
            for (var x = 0; x < locked.Size.Width; x += 3)
            {
                colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
            }
        }

        Assert.True(colours.Count > 8, $"The {name} swatch board rendered blank ({colours.Count} colours).");
    }
}
