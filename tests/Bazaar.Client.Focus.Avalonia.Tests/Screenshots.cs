using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Bazaar.Client.Focus.Avalonia.Tests;

/// <summary>
/// Saves what a headless window shows as a PNG into <c>BAZAAR_SCREENSHOT_DIR</c> (nothing is written when it is unset), and fails
/// on a frame of one flat colour (same pattern as tests/Bazaar.Client.ServerE2E.Tests/Screenshots.cs).
/// </summary>
internal static class Screenshots
{
    public const string DirectoryVariable = "BAZAAR_SCREENSHOT_DIR";

    public static WriteableBitmap Capture(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
    }

    public static void Save(Window window, string name)
    {
        using var bitmap = Capture(window);
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    /// <summary>The pixel at (<paramref name="x"/>, <paramref name="y"/>) as 0xAARRGGBB, whichever byte order the frame uses (opaque frames only).</summary>
    public static uint Pixel(WriteableBitmap bitmap, int x, int y)
    {
        using var locked = bitmap.Lock();
        var offset = (y * locked.RowBytes) + (x * 4);
        var b0 = System.Runtime.InteropServices.Marshal.ReadByte(locked.Address, offset);
        var b1 = System.Runtime.InteropServices.Marshal.ReadByte(locked.Address, offset + 1);
        var b2 = System.Runtime.InteropServices.Marshal.ReadByte(locked.Address, offset + 2);
        var a = System.Runtime.InteropServices.Marshal.ReadByte(locked.Address, offset + 3);
        var (r, b) = locked.Format == PixelFormat.Rgba8888 ? (b0, b2) : (b2, b0);
        return ((uint)a << 24) | ((uint)r << 16) | ((uint)b1 << 8) | b;
    }

    // Counts distinct colours over a coarse grid. Text, borders and fields give many; an empty pane gives one or two.
    private static void AssertNotBlank(WriteableBitmap bitmap, string name)
    {
        var colours = new HashSet<int>();
        using var locked = bitmap.Lock();
        var width = locked.Size.Width;
        var height = locked.Size.Height;
        for (var y = 0; y < height; y += 3)
        {
            for (var x = 0; x < width; x += 3)
            {
                colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
            }
        }

        Assert.True(colours.Count > 8, $"The {name} screen rendered blank ({colours.Count} colours).");
    }
}
