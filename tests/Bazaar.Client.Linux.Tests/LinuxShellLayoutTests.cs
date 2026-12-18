using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Bazaar.Client.Focus;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Shell;

namespace Bazaar.Client.Linux.Tests;

/// <summary>
/// The real Linux head in the doc 100 section 2 shell: the GC rail, the chat and the pane tabs side by side when wide, one column when
/// compact, the status bar along the bottom. Frames of each bundled theme go to <c>BAZAAR_SCREENSHOT_DIR</c> when it is set; a blank
/// frame fails the test.
/// </summary>
public sealed class LinuxShellLayoutTests : IDisposable
{
    private const string _directoryVariable = "BAZAAR_SCREENSHOT_DIR";
    private readonly string _state = Path.Combine(Path.GetTempPath(), "bazaar-linux-shell-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private LinuxHead Create(string theme)
    {
        LinuxTheme.Apply(Application.Current, theme, _ => { });
        var paths = new LinuxPaths(_state);
        var updates = UpdateHost.Create(_ => null, _state, _ => { }, TimeProvider.System, action => action());
        return LinuxHead.Create(new LinuxHeadOptions(null, paths, [], updates, _state, "test", _ => { }));
    }

    private static ShellColumns Shell(LinuxHead head) => head.Window.GetLogicalDescendants().OfType<ShellColumns>().Single();

    private static void Show(LinuxHead head, double width)
    {
        head.Window.Width = width;
        head.Window.Height = 950;
        head.Window.Show();
        head.Window.UpdateLayout();
    }

    [AvaloniaFact]
    public async Task The_head_lays_out_the_rail_the_chat_and_the_pane_tabs_over_the_status_bar()
    {
        await using var head = Create("void");
        Show(head, 1500);
        var shell = Shell(head);

        Assert.False(shell.IsCompact);
        Assert.NotNull(shell.RailColumn);
        Assert.NotNull(shell.ChatColumn);
        Assert.Single(shell.PanesColumn!.GetLogicalDescendants().OfType<Grid>(), g => g.Name == LayoutRenderer.TabsName);
        Assert.True(shell.StatusBar.IsVisible);
        Assert.Same(head.Regions, shell.Regions);
        head.Window.Close();
    }

    [AvaloniaFact]
    public async Task The_status_bar_shows_what_the_head_model_says()
    {
        await using var head = Create("void");
        Show(head, 1500);

        head.StatusBar.Pending = "3g";
        head.StatusBar.Connection = ConnectionState.Live;

        var texts = Shell(head).StatusBar.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Name is { Length: > 0 }).ToDictionary(t => t.Name!, t => t.Text, StringComparer.Ordinal);
        Assert.Equal("3g", texts[StatusBarView.PendingName]);
        Assert.Equal("Live", texts[StatusBarView.ConnectionName]);
        head.Window.Close();
    }

    [AvaloniaFact]
    public async Task Compact_shows_the_chat_column_and_follows_the_region_map()
    {
        await using var head = Create("void");
        Show(head, 900);
        var shell = Shell(head);

        Assert.True(shell.IsCompact);
        Assert.True(shell.ChatColumn!.IsVisible);
        Assert.False(shell.RailColumn!.IsVisible || shell.PanesColumn!.IsVisible);

        head.Regions.Focus(FocusRegion.Panes);
        head.Window.UpdateLayout();
        Assert.True(shell.PanesColumn!.IsVisible);
        Assert.False(shell.ChatColumn.IsVisible);
        head.Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void", 1500)]
    [InlineData("graphite", 1500)]
    [InlineData("paper", 1500)]
    [InlineData("void", 900)]
    public async Task Shell_frames_render_in_each_theme(string theme, int width)
    {
        await using var head = Create(theme);
        head.StatusBar.Mode = "Normal";
        head.StatusBar.Pending = "3g";
        head.StatusBar.Region = "Chat";
        head.StatusBar.Connection = ConnectionState.Live;
        Show(head, width);
        head.Regions.Focus(FocusRegion.Chat);
        head.Window.UpdateLayout();

        Save(head.Window, $"shell-{theme}-{width}");
        head.Window.Close();
    }

    // Doc 93 "Materials": the window and rail take a tinted translucent surface where the session composites (here an X11 session),
    // and everything is opaque when the person asks for less transparency (a high-contrast GTK theme stands in for it on Linux). The
    // chat and the pane area are opaque in both.
    [AvaloniaTheory]
    [InlineData("void", 1500, true)]
    [InlineData("graphite", 1500, true)]
    [InlineData("paper", 1500, true)]
    [InlineData("void", 900, true)]
    [InlineData("graphite", 900, true)]
    [InlineData("paper", 900, true)]
    [InlineData("void", 1500, false)]
    [InlineData("graphite", 1500, false)]
    [InlineData("paper", 1500, false)]
    [InlineData("void", 900, false)]
    [InlineData("graphite", 900, false)]
    [InlineData("paper", 900, false)]
    public async Task Shell_frames_render_with_a_translucent_and_an_opaque_material(string theme, int width, bool translucent)
    {
        string? backend = Environment.GetEnvironmentVariable(Display.DisplayBackendSelector.OverrideVariable);
        string? gtk = Environment.GetEnvironmentVariable("GTK_THEME");
        Environment.SetEnvironmentVariable(Display.DisplayBackendSelector.OverrideVariable, "x11");
        Environment.SetEnvironmentVariable("GTK_THEME", translucent ? null : "HighContrast");
        try
        {
            await using var head = Create(theme);
            head.StatusBar.Region = "Rail";
            Show(head, width);
            head.Regions.Focus(FocusRegion.Rail);
            head.Window.UpdateLayout();
            var shell = Shell(head);

            Assert.Equal(translucent, shell.RailShowsBackdrop);
            Assert.Equal(translucent, ((Avalonia.Media.ISolidColorBrush)head.Window.Background!).Color.A < 255);
            if (!shell.IsCompact)
            {
                // Doc 100 section 2: the rail is 260 px; the chat stays on an opaque brush whatever the material.
                Assert.Equal(260, Math.Round(shell.RailColumn!.Bounds.Right));
                Assert.Equal(255, ((Avalonia.Media.ISolidColorBrush)shell.ChatColumn!.Background!).Color.A);
            }

            // The headless window has no desktop behind it, so the translucent frame is laid over a stand-in wallpaper to show what
            // the material lets through; the opaque frame must look the same over any wallpaper.
            Save(head.Window, $"shell-{theme}-{width}-{(translucent ? "translucent" : "opaque")}", overWallpaper: true);
            head.Window.Close();
        }
        finally
        {
            Environment.SetEnvironmentVariable(Display.DisplayBackendSelector.OverrideVariable, backend);
            Environment.SetEnvironmentVariable("GTK_THEME", gtk);
        }
    }

    [AvaloniaFact]
    public async Task With_no_region_focused_the_columns_are_split_by_single_hairlines()
    {
        await using var head = Create("void");
        Show(head, 1500);

        Assert.Null(head.Regions.Active);
        Save(head.Window, "shell-void-1500-nothing-focused");
        head.Window.Close();
    }

    private static void Save(Window window, string name, bool overWallpaper = false)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = overWallpaper ? OverWallpaper(window) : window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable(_directoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    // The headless frame buffer is opaque and drops the window's alpha, so this renders the window, its background included, onto a
    // transparent bitmap and lays that over a diagonal stand-in wallpaper (a saturated orange to blue sweep, so any translucency
    // shows). An opaque window looks the same over any wallpaper.
    private static WriteableBitmap OverWallpaper(Window window)
    {
        var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
        using var rendered = new RenderTargetBitmap(size, new Avalonia.Vector(96, 96));
        rendered.Render(window);
        int stride = size.Width * 4;
        var pixels = new byte[stride * size.Height];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            rendered.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        var result = new WriteableBitmap(size, new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        using var locked = result.Lock();
        for (var y = 0; y < size.Height; y++)
        {
            for (var x = 0; x < size.Width; x++)
            {
                int i = (y * stride) + (x * 4);
                double a = pixels[i + 3] / 255.0;
                double t = (double)(x + y) / (size.Width + size.Height);
                // Blue, green, red: the render target is premultiplied Bgra8888.
                double[] wall = [30 + (t * 200), 110, 240 - (t * 200)];
                var row = new byte[4];
                for (var c = 0; c < 3; c++)
                {
                    row[c] = (byte)Math.Clamp(Math.Round(pixels[i + c] + ((1 - a) * wall[c])), 0, 255);
                }

                row[3] = 255;
                System.Runtime.InteropServices.Marshal.Copy(row, 0, locked.Address + (y * locked.RowBytes) + (x * 4), 4);
            }
        }

        return result;
    }

    // Counts distinct colours over a coarse grid: a shell with text, borders and chips gives many, a blank frame one or two.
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

        Assert.True(colours.Count > 8, $"The {name} frame rendered blank ({colours.Count} colours).");
    }
}
