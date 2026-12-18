using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Bazaar.Client.Focus;
using Bazaar.Client.Shell;

namespace Bazaar.Client.Gc.Tests;

/// <summary>
/// Doc 100 section 4, Rail: "the selected row has an accent bar and the selected fill; the active-region ring applies to the whole
/// rail". In the shell the rail's column reaches past the window's edge and the region ring is drawn over it, so a bar on the row's
/// very edge sat under the ring and could not be seen. The bar now sits just inside the ring.
/// </summary>
public sealed class GcRailSelectionBarTests
{
    [AvaloniaTheory]
    [InlineData("void", true)]
    [InlineData("void", false)]
    [InlineData("paper", true)]
    public void The_selected_rows_accent_bar_shows_inside_the_rail_ring(string themeName, bool railActive)
    {
        using var theme = new BundledTheme(themeName);
        var list = RailFixture.Model();
        list.Choose(RailFixture.Mira);
        var view = new GcListView(list, () => RailFixture.Now);
        var regions = new RegionMap();
        regions.Register(FocusRegion.Rail, list.Selection);
        using var shell = new ShellColumns(new Border { Child = view }, new Border(), new Border(), new StatusBarModel(), regions);
        var window = new Window { Width = 1500, Height = 950, Content = shell };
        window.Show();
        if (railActive) regions.Focus(FocusRegion.Rail);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var row = view.RowViews[list.Selection.Selected];
        Assert.True(row.ShowsSelectionBar);
        Assert.Equal(2, row.BarInset);
        var origin = row.TranslatePoint(default, window)!.Value;
        var y = (int)(origin.Y + (row.Bounds.Height / 2));
        var bar = (int)Math.Round(origin.X + row.BarInset);

        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame.");
        var accent = theme.Colour("color.accent.default");
        var fill = theme.Colour("color.state.selected");
        Assert.Equal(accent, Pixel(frame, bar, y));
        Assert.Equal(accent, Pixel(frame, bar + 1, y));
        Assert.NotEqual(accent, Pixel(frame, bar + 3, y));
        Assert.Equal(fill, Pixel(frame, bar + 6, y));
        window.Close();
    }

    // One pixel of the frame as an opaque colour, whichever byte order the headless platform renders in.
    private static Avalonia.Media.Color Pixel(Avalonia.Media.Imaging.WriteableBitmap frame, int x, int y)
    {
        using var locked = frame.Lock();
        var at = (y * locked.RowBytes) + (x * 4);
        byte B(int i) => System.Runtime.InteropServices.Marshal.ReadByte(locked.Address, at + i);
        return locked.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Avalonia.Media.Color.FromRgb(B(0), B(1), B(2))
            : Avalonia.Media.Color.FromRgb(B(2), B(1), B(0));
    }
}
