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
        // The GPU path frames the layout through the pane camera (no tile spread): every star must land inside the canvas column,
        // with room for its title on the right. Positions reach the GPU as layout * _gpuScale, so the screen position is the camera's
        // projection of that scaled point.
        var canvasControl = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view).First(v => v.GetType().Name == "ConstellationCanvas") as Control;
        double canvasWidth = canvasControl!.Bounds.Width;
        double canvasHeight = canvasControl.Bounds.Height;
        double gpuScale = (double)typeof(ConstellationPaneView).GetField("_gpuScale", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(view)!;
        Assert.True(gpuScale > 0 && double.IsFinite(gpuScale), "the fit scale is not set");
        var screen = pane.TileNodes.Select(n =>
        {
            var (x, y) = pane.Camera.WorldToScreen((float)(n.X * gpuScale), (float)(n.Y * gpuScale), (int)canvasWidth, (int)canvasHeight);
            return (X: (double)x, Y: (double)y);
        }).ToList();
        Assert.Equal(4, screen.Count);
        Assert.True(screen.Min(p => p.X) > 12, "a star is at the left edge");
        Assert.True(screen.Max(p => p.X) < canvasWidth - 100, "the right-most star leaves no room for its title");
        Assert.True(screen.Min(p => p.Y) > 8 && screen.Max(p => p.Y) < canvasHeight - 8, "a star is outside the canvas vertically");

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
