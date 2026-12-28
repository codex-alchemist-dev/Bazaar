using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;

namespace Bazaar.Client.Theme.Avalonia.Tests;

/// <summary>
/// Saves what a headless window shows as a PNG so a person can look at it. The folder comes from <c>BAZAAR_SCREENSHOT_DIR</c>;
/// with none set nothing is written. A frame of one flat colour is a blank screen and fails the test.
/// </summary>
internal static class Screenshots
{
    public const string DirectoryVariable = "BAZAAR_SCREENSHOT_DIR";

    public static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    // Counts distinct colours over a coarse grid. Text, borders and fields give many; an empty window gives one or two.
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

        Assert.True(colours.Count > 8, $"The {name} frame rendered blank ({colours.Count} colours).");
    }
}
