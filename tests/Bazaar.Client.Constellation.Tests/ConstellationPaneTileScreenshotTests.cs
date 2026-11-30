using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Constellation.Abstractions;
using Bazaar.Client.Core.Panes;
using Bazaar.Contracts.Graph;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Constellation.Tests;

/// <summary>
/// The pane as the Linux head shows it after the graph read: titled nodes, tile positions that sit close together in the layout's own
/// units. The camera must frame them and the labels must be the titles, not the ids (doc 19).
/// </summary>
public sealed class ConstellationPaneTileScreenshotTests
{
    private sealed class FixedTiles(TileFrame frame) : IConstellationTileSource
    {
        public Task<TileFrame?> GetFrameAsync(ViewportRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<TileFrame?>(frame with { ViewId = request.ViewId, GraphVersion = request.GraphVersion });
    }

    [AvaloniaFact]
    public async Task Titled_nodes_are_framed_in_the_pane_and_the_camera_zooms_to_fit()
    {
        const string model = """
            {"graphVersion":5,"clustersOnly":false,"nodeCount":4,
             "nodes":[{"id":"a","label":"Dev chat","kind":"gc"},{"id":"b","label":"Write the docs","kind":"task"},
                      {"id":"c","label":"Ship the docs","kind":"task"},{"id":"d","label":"2c1f9ab","kind":"commit"}],
             "edges":[{"from":"b","to":"c","kind":"DependsOn"},{"from":"b","to":"a","kind":"Parent"}]}
            """;
        var frame = new TileFrame("constellation", 5, 1, new TileKey(0, 0, 0), Bazaar.Contracts.Graph.ZoomTier.Near, 3, ["a", "b", "c", "d"],
            new float[] { 0.1f, 0.2f, 0, 0.5f, 0.35f, 0, 0.55f, 0.1f, 0, 0.3f, -0.4f, 0 }, []);
        var pane = new ConstellationPaneViewModel(ConstellationTestPanes.Descriptor(PaneKinds.Constellation, model), new FixedTiles(frame), 5000);
        var view = new ConstellationPaneView(pane, null);
        // As the head hosts it: a tab's scroll viewer, the card, the title above the pane. The pane must fill the tab, not sit at its minimum height.
        var card = new Border { Margin = new Avalonia.Thickness(16), Padding = new Avalonia.Thickness(16), Child = new ContentControl { VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch, Content = Bazaar.Client.Panes.Avalonia.AvaloniaPaneViews.WithTitle("Constellation", view) } };
        var window = new Window { Content = new ScrollViewer { Content = card }, Width = 900, Height = 700 };
        window.Show();

        // The list's row template is also asked to build for a null item (the real theme's presenter does); it must give an empty control, not throw.
        var rowList = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view).OfType<ListBox>().Single();
        Assert.NotNull(rowList.ItemTemplate!.Build(null));
        Assert.NotNull(rowList.ItemTemplate.Build(rowList.Items.Cast<object>().First()));

        for (int i = 0; i < 100 && pane.TileNodes.Count == 0; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(4, pane.TileNodes.Count);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        // Spread inside the canvas column (the node list takes the last 190px): inside it, with room for the title, and apart from each other.
        var canvasControl = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view).First(v => v.GetType().Name == "ConstellationCanvas") as Control;
        double canvasWidth = canvasControl!.Bounds.Width;
        double canvasHeight = canvasControl.Bounds.Height;
        var display = (Dictionary<string, (float X, float Y)>)typeof(ConstellationPaneView).GetField("_display", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(view)!;
        Assert.Equal(4, display.Count);
        Assert.True(display.Values.Min(p => p.X) > 12, "a star is at the left edge");
        Assert.True(display.Values.Max(p => p.X) < canvasWidth - 100, "the right-most star leaves no room for its title");
        Assert.True(display.Values.Min(p => p.Y) > 8 && display.Values.Max(p => p.Y) < canvasHeight - 8, "a star is outside the canvas vertically");
        var all = display.Values.ToList();
        for (int i = 0; i < all.Count; i++)
        {
            for (int j = i + 1; j < all.Count; j++)
            {
                double d = Math.Sqrt(Math.Pow(all[i].X - all[j].X, 2) + Math.Pow(all[i].Y - all[j].Y, 2));
                Assert.True(d >= 71, $"two stars are only {d}px apart");
            }
        }

        Assert.True(view.Bounds.Height > 500, $"the pane is {view.Bounds.Height}px tall in a 700px window");
        var list = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view).OfType<ListBox>().Single();
        Assert.True(list.IsVisible, "the node list is hidden");
        Assert.Equal(4, list.ItemCount);
        Assert.True(list.Bounds.Width > 150, $"list is {list.Bounds.Width}px wide");

        for (int i = 0; i < 5; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(30, TestContext.Current.CancellationToken);
        }

        using var captured = window.CaptureRenderedFrame();
        string? dir = Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(dir) && captured is not null)
        {
            Directory.CreateDirectory(dir);
            using var file = File.Create(Path.Combine(dir, "constellation-titled.png"));
            captured.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }

        window.Close();
    }
}
