using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Constellation;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation.Tests;

/// <summary>The pane lists its nodes beside the graph surface and can be captured as a frame. The graph itself is drawn by Vulkan only; headless has no device, so the frame carries the error and the node list.</summary>
public class ConstellationPaneScreenshotTests
{
    private static readonly string[] _kinds = ["gc", "task", "pr", "commit", "note", "screenshot"];

    [AvaloniaFact]
    public void Pane_lists_every_node_and_can_be_saved_as_a_screenshot()
    {
        var nodes = new StringBuilder();
        var edges = new StringBuilder();
        var xy = new List<float>();
        const int count = 60;
        for (int i = 0; i < count; i++)
        {
            nodes.Append(i == 0 ? "" : ",").Append(CultureInfo.InvariantCulture, $"{{\"id\":\"n{i}\",\"label\":\"Node {i}\",\"kind\":\"{_kinds[i % _kinds.Length]}\"}}");
            if (i > 0)
            {
                edges.Append(i == 1 ? "" : ",").Append(CultureInfo.InvariantCulture, $"{{\"from\":\"n{i}\",\"to\":\"n{(i - 1) / 2}\"}}");
            }

            double angle = i * 2.399963;
            double radius = 14 * Math.Sqrt(i + 1);
            xy.Add((float)(Math.Cos(angle) * radius));
            xy.Add((float)(Math.Sin(angle) * radius));
        }

        var pane = new ConstellationPaneViewModel(ConstellationTestPanes.Descriptor(PaneKinds.Constellation,
            string.Create(CultureInfo.InvariantCulture, $"{{\"nodes\":[{nodes}],\"edges\":[{edges}]}}")));
        var view = new ConstellationPaneView(pane);
        var window = new Window { Content = view, Width = 900, Height = 600 };
        window.Show();
        Assert.True(view.ApplyFrame(new RenderFrame(1, 1, 2, xy.ToArray())));
        pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "n3"));

        var list = view.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal(count, list.ItemCount);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        string? dir = Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            using var file = File.Create(Path.Combine(dir, "constellation-pane.png"));
            frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }

        window.Close();
    }
}
