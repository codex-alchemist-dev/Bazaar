using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Bazaar.Client.Icons.Avalonia.Tests;

/// <summary>The icon control (docs/design/100 section 4, Icons): cached geometry, size, text colour, stroke and accessibility.</summary>
public class BazaarIconTests
{
    public static TheoryData<IconKind> Kinds() => [.. IconCatalog.All];

    [AvaloniaTheory]
    [MemberData(nameof(Kinds))]
    public void Geometry_parses_and_lies_on_the_grid(IconKind kind)
    {
        var geometry = BazaarIcon.GeometryFor(kind);
        var pen = new Pen(Brushes.White, IconCatalog.StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        var shape = geometry.Bounds;
        var ink = geometry.GetRenderBounds(pen);

        Assert.True(shape.Width > 0 || shape.Height > 0, $"{kind} parsed to an empty geometry.");
        Assert.True(ink.X >= 0 && ink.Y >= 0 && ink.Right <= 24 && ink.Bottom <= 24, $"{kind} inks {ink}, outside the 24 grid.");
    }

    [AvaloniaFact]
    public void Geometry_is_parsed_once_per_kind()
    {
        Assert.Same(BazaarIcon.CachedGeometry(IconKind.Vault), BazaarIcon.CachedGeometry(IconKind.Vault));
        Assert.NotSame(BazaarIcon.CachedGeometry(IconKind.Vault), BazaarIcon.CachedGeometry(IconKind.Lock));
    }

    [AvaloniaFact]
    public void Callers_get_a_copy_of_the_geometry()
    {
        var shared = BazaarIcon.CachedGeometry(IconKind.Bell);
        var before = shared.Bounds;
        var copy = BazaarIcon.GeometryFor(IconKind.Bell);

        Assert.NotSame(shared, copy);
        Assert.Equal(before, copy.Bounds);

        copy.Transform = new ScaleTransform(2, 2);

        Assert.Null(shared.Transform);
        Assert.Equal(before, shared.Bounds);
    }

    [AvaloniaFact]
    public void Shrinks_to_a_smaller_slot()
    {
        var icon = new BazaarIcon { Kind = IconKind.Circle, Size = 48, Width = 24, Height = 24, Foreground = Brushes.Red };
        var window = Host(icon, Brushes.Black);

        using var frame = Capture(window);

        Assert.True(Count(frame, IsRed, 0, 0, 24, 24) > 20, "The ring did not draw inside its slot.");
        Assert.Equal(0, Count(frame, IsRed, 24, 0, 40, 64) + Count(frame, IsRed, 0, 24, 24, 40));
        window.Close();
    }

    [AvaloniaFact]
    public void Repeated_kind_changes_keep_one_automation_value()
    {
        var icon = new BazaarIcon();
        foreach (var kind in IconCatalog.All)
        {
            icon.Kind = kind;
            icon.IsDecorative = !icon.IsDecorative;
        }

        icon.IsDecorative = false;
        icon.Kind = IconKind.Lock;

        Assert.Equal("Lock", AutomationProperties.GetName(icon));
        Assert.Equal(AccessibilityView.Default, AutomationProperties.GetAccessibilityView(icon));
    }

    [AvaloniaFact]
    public void Sizes_to_its_size_property_with_a_scaled_stroke()
    {
        var icon = new BazaarIcon();
        icon.Measure(Size.Infinity);

        Assert.Equal(16, icon.Size);
        Assert.Equal(new Size(16, 16), icon.DesiredSize);
        Assert.Equal(1.75 * 16 / 24, icon.StrokeThickness, 9);

        icon.Size = 24;
        icon.Measure(Size.Infinity);

        Assert.Equal(new Size(24, 24), icon.DesiredSize);
        Assert.Equal(1.75, icon.StrokeThickness, 9);
    }

    [AvaloniaFact]
    public void Rejects_a_negative_or_infinite_size()
    {
        var icon = new BazaarIcon();

        Assert.Throws<ArgumentException>(() => icon.Size = -1);
        Assert.Throws<ArgumentException>(() => icon.Size = double.PositiveInfinity);
    }

    [AvaloniaFact]
    public void Takes_the_text_colour_of_its_container()
    {
        var icon = new BazaarIcon();
        var holder = new Border { Child = icon };
        TextElement.SetForeground(holder, Brushes.Coral);
        var button = new Button { Foreground = Brushes.Teal, Content = new BazaarIcon() };
        var window = new Window { Content = new StackPanel { Children = { holder, button } } };
        window.Show();

        Assert.Same(Brushes.Coral, icon.Foreground);
        Assert.Same(Brushes.Teal, ((BazaarIcon)button.Content!).Foreground);
        window.Close();
    }

    [AvaloniaFact]
    public void Foreground_follows_a_theme_brush()
    {
        var icon = new BazaarIcon();
        var window = new Window { Content = icon };
        window.Resources["Bazaar.brush.color.text.secondary"] = new SolidColorBrush(Colors.SlateGray);
        icon.Bind(BazaarIcon.ForegroundProperty, icon.GetResourceObservable("Bazaar.brush.color.text.secondary"));
        window.Show();

        Assert.Equal(Colors.SlateGray, Assert.IsType<SolidColorBrush>(icon.Foreground).Color);

        window.Resources["Bazaar.brush.color.text.secondary"] = new SolidColorBrush(Colors.Gold);

        Assert.Equal(Colors.Gold, Assert.IsType<SolidColorBrush>(icon.Foreground).Color);
        window.Close();
    }

    [AvaloniaFact]
    public void Strokes_in_the_foreground_without_filling()
    {
        var icon = new BazaarIcon { Kind = IconKind.Circle, Size = 48, Foreground = Brushes.Red };
        var window = Host(icon, Brushes.Black);

        using var frame = Capture(window);

        Assert.True(Count(frame, IsRed, 0, 0, 48, 48) > 50, "The ring drew no red stroke.");
        Assert.Equal(0, Count(frame, IsRed, 20, 20, 8, 8));
        window.Close();
    }

    [AvaloniaFact]
    public void Fills_a_solid_kind()
    {
        var icon = new BazaarIcon { Kind = IconKind.DotFilled, Size = 48, Foreground = Brushes.Red };
        var window = Host(icon, Brushes.Black);

        using var frame = Capture(window);

        Assert.Equal(64, Count(frame, IsRed, 20, 20, 8, 8));
        window.Close();
    }

    [AvaloniaFact]
    public void Draws_nothing_without_a_foreground()
    {
        var icon = new BazaarIcon { Kind = IconKind.Circle, Size = 48, Foreground = null };
        var window = Host(icon, Brushes.Black);

        using var frame = Capture(window);

        Assert.Equal(0, Count(frame, p => p.R > 16 || p.G > 16 || p.B > 16, 0, 0, 48, 48));
        window.Close();
    }

    [AvaloniaFact]
    public void Changing_the_kind_redraws()
    {
        var icon = new BazaarIcon { Kind = IconKind.Circle, Size = 48, Foreground = Brushes.Red };
        var window = Host(icon, Brushes.Black);
        using var ring = Capture(window);
        var before = Count(ring, IsRed, 20, 20, 8, 8);

        icon.Kind = IconKind.Plus;
        using var plus = Capture(window);

        Assert.Equal(0, before);
        Assert.True(Count(plus, IsRed, 20, 20, 8, 8) > 0, "The plus did not replace the ring.");
        window.Close();
    }

    [AvaloniaFact]
    public void Names_itself_after_its_kind_as_an_image()
    {
        var icon = new BazaarIcon { Kind = IconKind.PullRequest };
        var window = new Window { Content = icon };
        window.Show();
        var peer = ControlAutomationPeer.CreatePeerForElement(icon);

        Assert.Equal("Pull request", AutomationProperties.GetName(icon));
        Assert.Equal("Pull request", peer.GetName());
        Assert.Equal(AutomationControlType.Image, peer.GetAutomationControlType());
        Assert.True(peer.IsControlElement());

        icon.Kind = IconKind.Bell;

        Assert.Equal("Bell", peer.GetName());
        window.Close();
    }

    [AvaloniaFact]
    public void A_decorative_icon_leaves_the_accessibility_tree()
    {
        var icon = new BazaarIcon { Kind = IconKind.Send, IsDecorative = true };
        var window = new Window { Content = icon };
        window.Show();
        var peer = ControlAutomationPeer.CreatePeerForElement(icon);

        Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(icon));
        Assert.False(peer.IsControlElement());
        Assert.True(string.IsNullOrEmpty(peer.GetName()));

        icon.IsDecorative = false;

        Assert.True(peer.IsControlElement());
        Assert.Equal("Send", peer.GetName());
        window.Close();
    }

    [AvaloniaFact]
    public void A_name_set_by_the_caller_wins()
    {
        var icon = new BazaarIcon { Kind = IconKind.Send };
        AutomationProperties.SetName(icon, "Send message");

        icon.Kind = IconKind.Attach;

        Assert.Equal("Send message", AutomationProperties.GetName(icon));
    }

    internal static Window Host(Control content, IBrush background)
    {
        var window = new Window
        {
            Width = 64,
            Height = 64,
            Background = background,
            Content = new Canvas { Children = { content } },
        };
        window.Show();
        return window;
    }

    internal static WriteableBitmap Capture(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
    }

    private static bool IsRed(Pixel p) => p.R > 200 && p.G < 60 && p.B < 60;

    internal readonly record struct Pixel(byte R, byte G, byte B);

    // Counts pixels in a rectangle that match a test, reading the frame as Bgra8888 or Rgba8888.
    internal static int Count(WriteableBitmap bitmap, Func<Pixel, bool> test, int x0, int y0, int width, int height)
    {
        using var locked = bitmap.Lock();
        var rgba = locked.Format == PixelFormats.Rgba8888;
        Assert.True(rgba || locked.Format == PixelFormats.Bgra8888, $"Unexpected frame format {locked.Format}.");
        var count = 0;
        for (var y = y0; y < y0 + height; y++)
        {
            for (var x = x0; x < x0 + width; x++)
            {
                var bgra = System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4));
                var pixel = rgba
                    ? new Pixel((byte)bgra, (byte)(bgra >> 8), (byte)(bgra >> 16))
                    : new Pixel((byte)(bgra >> 16), (byte)(bgra >> 8), (byte)bgra);
                if (test(pixel))
                {
                    count++;
                }
            }
        }

        return count;
    }
}
