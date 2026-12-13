using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using Bazaar.Contracts.Panes;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation.Tests;

/// <summary>
/// The Constellation pane chrome (the node list beside the sky and the notices over it) takes its colours from the theme (doc 101
/// sections 1.1 and 6), while the sky keeps the renderer's black on every theme.
/// </summary>
public class ConstellationChromeThemeTests
{
    private static readonly string[] _kinds = ["gc", "task", "pr", "commit", "note", "screenshot"];
    private static readonly string[] _labels = ["Launch plan", "Kanban: ship 0.2", "PR 2817 phone shell", "a1b2c3d", "Standup notes", "Board screenshot"];

    private static (ConstellationPaneView View, float[] Xy) Graph(int count)
    {
        var nodes = new StringBuilder();
        var edges = new StringBuilder();
        var xy = new List<float>();
        for (int i = 0; i < count; i++)
        {
            string label = _labels[i % _labels.Length] + (i < _labels.Length ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" {i}"));
            nodes.Append(i == 0 ? "" : ",").Append(CultureInfo.InvariantCulture, $"{{\"id\":\"n{i}\",\"label\":\"{label}\",\"kind\":\"{_kinds[i % _kinds.Length]}\"}}");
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
        return (new ConstellationPaneView(pane), xy.ToArray());
    }

    private static IBrush Token(string token) => (IBrush)Application.Current!.FindResource("Bazaar.brush." + token)!;

    [AvaloniaFact]
    public void The_node_list_sits_on_the_pane_surface_with_a_sentence_case_heading()
    {
        ThemedFrames.Apply("void");
        var (view, xy) = Graph(12);
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();
        Assert.True(view.ApplyFrame(new RenderFrame(1, 1, 2, xy)));

        var heading = view.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "Nodes");
        var side = Assert.IsType<Grid>(heading.Parent);
        Assert.Same(Token("color.background.surface"), side.Background);
        Assert.DoesNotContain(view.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "NODES");

        ThemedFrames.Apply("paper");
        Assert.Same(Token("color.background.surface"), side.Background);
        Assert.Equal(Colors.Black, Assert.IsAssignableFrom<ISolidColorBrush>(view.Background).Color);
        window.Close();
    }

    [AvaloniaFact]
    public void The_focused_node_takes_the_accent_and_carries_no_arrow()
    {
        ThemedFrames.Apply("void");
        var (view, xy) = Graph(12);
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();
        Assert.True(view.ApplyFrame(new RenderFrame(1, 1, 2, xy)));
        view.Pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "n3"));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var focused = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "a1b2c3d");
        Assert.Same(Token("color.text.accent"), focused.Foreground);
        Assert.Equal(FontWeight.SemiBold, focused.FontWeight);
        // Colour is not the only signal: the focused row also has a leading bar and says "focused".
        var row = focused.FindAncestorOfType<Border>()!;
        Assert.Equal(2, row.BorderThickness.Left);
        Assert.Same(Token("color.accent.default"), row.BorderBrush);
        Assert.Equal("a1b2c3d, commit, focused", Avalonia.Automation.AutomationProperties.GetName(row));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith('▶') == true);
        window.Close();
    }

    [AvaloniaFact]
    public void The_no_data_notice_is_a_raised_card_over_the_sky()
    {
        ThemedFrames.Apply("void");
        var view = new ConstellationPaneView(new ConstellationPaneViewModel(ConstellationTestPanes.Descriptor(PaneKinds.Constellation)));
        var window = new Window { Content = view, Width = 900, Height = 700 };
        window.Show();

        Assert.True(view.ShowsPlaceholder);
        var card = view.GetLogicalDescendants().OfType<Border>().Single(b => b.Child is TextBlock { Text: var text } && text!.StartsWith("No graph data yet", StringComparison.Ordinal));
        Assert.True(card.IsVisible);
        Assert.Same(Token("color.surface.raised"), card.Background);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Constellation_chrome_renders_in_the_bundled_themes(string theme)
    {
        ThemedFrames.Apply(theme);
        var (view, xy) = Graph(24);
        ThemedFrames.Save(ThemedFrames.Pane("Constellation", view), $"constellation-{theme}", 900, 700, () =>
        {
            Assert.True(view.ApplyFrame(new RenderFrame(1, 1, 2, xy)));
            view.Pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "n3"));
        });
    }
}
