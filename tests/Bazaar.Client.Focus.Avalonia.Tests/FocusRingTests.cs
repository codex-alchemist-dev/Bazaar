using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Bazaar.Client.Focus.Avalonia.Tests;

/// <summary>The focus ring of doc 100 section 3.4: a 2 px token-coloured ring on the active region, hairlines elsewhere, no layout change.</summary>
public sealed class FocusRingTests
{
    private static readonly uint _accent = 0xFFA1BCFF;
    private static readonly uint _hairline = 0xFF262B36;

    [AvaloniaFact]
    public void Ring_follows_the_active_region_across_three_regions()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;

        AssertRings(shell, null);
        map.MoveRegion(1);
        AssertRings(shell, FocusRegion.Chat);
        map.MoveRegion(-1);
        AssertRings(shell, FocusRegion.Rail);
        map.MoveRegion(2);
        AssertRings(shell, FocusRegion.Panes);
        map.Clear();
        AssertRings(shell, null);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Ring_is_drawn_on_the_region_edge_in_the_token_colours()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;

        map.Focus(FocusRegion.Chat);
        using (var frame = Screenshots.Capture(shell.Window))
        {
            Assert.Equal(_accent, TopEdgePixel(frame, shell, shell.ChatRegion, 0));
            Assert.Equal(_accent, TopEdgePixel(frame, shell, shell.ChatRegion, 1));
            Assert.Equal(_hairline, TopEdgePixel(frame, shell, shell.RailRegion, 0));
            Assert.Equal(_hairline, TopEdgePixel(frame, shell, shell.PanesRegion, 0));
        }

        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Ring_never_changes_layout()
    {
        var shell = new MockShell();
        MockShell.AddTokens(shell.Window.Resources);
        shell.Window.Show();
        var before = Bounds(shell);

        var map = new RegionMap();
        using var ring = FocusRing.Attach(map, shell.Window);
        foreach (var region in RegionMap.Order)
        {
            map.Focus(region);
            shell.Window.UpdateLayout();
            Assert.Equal(before, Bounds(shell));
        }

        shell.Window.Close();
    }

    [AvaloniaFact]
    public void A_theme_brush_change_recolours_the_ring_live()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;
        map.Focus(FocusRegion.Rail);

        var newAccent = new SolidColorBrush(Color.Parse("#FFB86B"));
        var newHairline = new SolidColorBrush(Color.Parse("#3A4150"));
        shell.Window.Resources["Bazaar.brush.color.accent.default"] = newAccent;
        shell.Window.Resources["Bazaar.brush.color.border.default"] = newHairline;

        Assert.Same(newAccent, FocusRing.RingOf(shell.RailRegion)!.BorderBrush);
        Assert.Same(newHairline, FocusRing.RingOf(shell.ChatRegion)!.BorderBrush);
        using (var frame = Screenshots.Capture(shell.Window))
        {
            Assert.Equal(0xFFFFB86B, TopEdgePixel(frame, shell, shell.RailRegion, 0));
            Assert.Equal(0xFF3A4150, TopEdgePixel(frame, shell, shell.ChatRegion, 0));
        }

        shell.Window.Close();
    }

    [AvaloniaFact]
    public void The_ring_colour_token_wins_over_the_accent_and_falls_back_when_removed()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;
        map.Focus(FocusRegion.Panes);
        var accent = shell.Window.Resources["Bazaar.brush.color.accent.default"];

        var ringBrush = new SolidColorBrush(Color.Parse("#7FFFD4"));
        shell.Window.Resources["Bazaar.brush.color.focus.ring"] = ringBrush;
        Assert.Same(ringBrush, FocusRing.RingOf(shell.PanesRegion)!.BorderBrush);

        shell.Window.Resources.Remove("Bazaar.brush.color.focus.ring");
        Assert.Same(accent, FocusRing.RingOf(shell.PanesRegion)!.BorderBrush);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Width_and_radius_come_from_tokens()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;
        shell.ChatRegion.ClearValue(Border.CornerRadiusProperty);
        map.Focus(FocusRegion.Chat);

        Assert.Equal(new CornerRadius(10), FocusRing.RingOf(shell.ChatRegion)!.CornerRadius);
        shell.Window.Resources["Bazaar.focus.ring.width"] = 3.0;
        shell.Window.Resources["Bazaar.radius.md"] = 4.0;

        Assert.Equal(new Thickness(3), FocusRing.RingOf(shell.ChatRegion)!.BorderThickness);
        Assert.Equal(new CornerRadius(4), FocusRing.RingOf(shell.ChatRegion)!.CornerRadius);
        Assert.Equal(new Thickness(FocusRing.HairlineWidth), FocusRing.RingOf(shell.RailRegion)!.BorderThickness);

        shell.Window.Resources.Remove("Bazaar.focus.ring.width");
        Assert.Equal(new Thickness(FocusRing.DefaultRingWidth), FocusRing.RingOf(shell.ChatRegion)!.BorderThickness);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void A_container_with_its_own_corner_radius_keeps_the_ring_on_its_edge()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;
        shell.Window.Resources["Bazaar.radius.md"] = 4.0;

        Assert.Equal(new CornerRadius(10), FocusRing.RingOf(shell.RailRegion)!.CornerRadius);
        shell.RailRegion.CornerRadius = new CornerRadius(0);
        Assert.Equal(new CornerRadius(0), FocusRing.RingOf(shell.RailRegion)!.CornerRadius);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Closing_the_window_removes_its_rings()
    {
        var (shell, map, _) = Open();
        Assert.NotNull(FocusRing.RingOf(shell.ChatRegion));

        shell.Window.Close();
        map.Focus(FocusRegion.Chat);

        Assert.Null(FocusRing.RingOf(shell.ChatRegion));
    }

    [AvaloniaFact]
    public void Containers_added_or_removed_later_gain_or_lose_their_ring()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;
        var grid = (Grid)shell.Window.Content!;

        grid.Children.Remove(shell.PanesRegion);
        Assert.Null(FocusRing.RingOf(shell.PanesRegion));
        Assert.DoesNotContain(AdornerLayer.GetAdornerLayer(shell.ChatRegion)!.Children, c => AdornerLayer.GetAdornedElement(c) == shell.PanesRegion);

        var late = new Border { Width = 50 };
        FocusRing.SetRegion(late, FocusRegion.Panes);
        Grid.SetColumn(late, 2);
        grid.Children.Add(late);
        map.Focus(FocusRegion.Panes);
        Assert.Equal(new Thickness(2), FocusRing.RingOf(late)!.BorderThickness);

        FocusRing.ClearRegion(late);
        Assert.Null(FocusRing.RingOf(late));
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void A_hidden_region_hides_its_ring_and_keeps_the_active_region()
    {
        var (shell, map, ring) = Open();
        using var _ = ring;
        map.Focus(FocusRegion.Rail);

        shell.RailRegion.IsVisible = false;
        map.SetVisibleRegions([FocusRegion.Chat]);

        Assert.False(FocusRing.RingOf(shell.RailRegion)!.IsVisible);
        Assert.Equal(FocusRegion.Rail, map.Active);
        shell.RailRegion.IsVisible = true;
        Assert.True(FocusRing.RingOf(shell.RailRegion)!.IsVisible);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void A_hidden_ancestor_hides_the_ring()
    {
        var shell = new MockShell();
        MockShell.AddTokens(shell.Window.Resources);
        var grid = (Grid)shell.Window.Content!;
        var column = new Panel();
        grid.Children.Remove(shell.ChatRegion);
        column.Children.Add(shell.ChatRegion);
        Grid.SetColumn(column, 1);
        grid.Children.Add(column);
        shell.Window.Show();
        var map = new RegionMap();
        using var ring = FocusRing.Attach(map, shell.Window);
        map.Focus(FocusRegion.Chat);

        column.IsVisible = false;
        using (var frame = Screenshots.Capture(shell.Window))
        {
            Assert.False(FocusRing.RingOf(shell.ChatRegion)!.IsVisible);
            Assert.Equal(0xFF000000, TopEdgePixel(frame, shell, column, 0));
        }

        column.IsVisible = true;
        shell.Window.UpdateLayout();
        Assert.True(FocusRing.RingOf(shell.ChatRegion)!.IsVisible);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Disposing_removes_every_ring()
    {
        var (shell, map, ring) = Open();
        var layer = AdornerLayer.GetAdornerLayer(shell.ChatRegion)!;
        var before = layer.Children.Count;

        ring.Dispose();
        map.Focus(FocusRegion.Chat);

        Assert.Null(FocusRing.RingOf(shell.ChatRegion));
        Assert.Equal(before - 3, layer.Children.Count);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Region_marks_round_trip()
    {
        var border = new Border();
        Assert.Null(FocusRing.GetRegion(border));

        FocusRing.SetRegion(border, FocusRegion.Panes);
        Assert.Equal(FocusRegion.Panes, FocusRing.GetRegion(border));

        FocusRing.ClearRegion(border);
        Assert.Null(FocusRing.GetRegion(border));
    }

    private static (MockShell Shell, RegionMap Map, IDisposable Ring) Open()
    {
        var shell = new MockShell();
        MockShell.AddTokens(shell.Window.Resources);
        shell.Window.Show();
        var map = new RegionMap();
        return (shell, map, FocusRing.Attach(map, shell.Window));
    }

    private static void AssertRings(MockShell shell, FocusRegion? active)
    {
        foreach (var (region, container) in new[] { (FocusRegion.Rail, shell.RailRegion), (FocusRegion.Chat, shell.ChatRegion), (FocusRegion.Panes, shell.PanesRegion) })
        {
            var ring = FocusRing.RingOf(container);
            Assert.NotNull(ring);
            var isActive = region == active;
            Assert.Equal(new Thickness(isActive ? 2 : 1), ring.BorderThickness);
            var colour = ((ISolidColorBrush)ring.BorderBrush!).Color;
            Assert.Equal(isActive ? MockShell.Accent : MockShell.Hairline, colour);
            Assert.False(ring.IsHitTestVisible);
        }
    }

    private static Rect[] Bounds(MockShell shell) =>
        [shell.RailRegion.Bounds, shell.ChatRegion.Bounds, shell.PanesRegion.Bounds, shell.Rail.Bounds];

    // The pixel `inset` px below the container's top edge, halfway across.
    private static uint TopEdgePixel(global::Avalonia.Media.Imaging.WriteableBitmap frame, MockShell shell, Control container, int inset)
    {
        var origin = container.TranslatePoint(default, shell.Window)!.Value;
        return Screenshots.Pixel(frame, (int)(origin.X + (container.Bounds.Width / 2)), (int)origin.Y + inset);
    }
}
