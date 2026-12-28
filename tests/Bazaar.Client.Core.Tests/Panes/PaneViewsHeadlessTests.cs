using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.RyuseiFuda.Panes;

namespace Bazaar.Client.Core.Tests.Panes;

public class PaneViewsHeadlessTests
{
    [AvaloniaFact]
    public void Each_first_party_pane_renders_to_a_frame()
    {
        var registry = TestPanes.CreateRegistry();
        var panes = new[]
        {
            registry.Create(PaneRegistryTests.Descriptor(Bazaar.Contracts.Panes.PaneKinds.Kanban, """
                {"tasks":[{"id":"t1","title":"Schema","state":"Ready","blocked":true}]}
                """)),
            registry.Create(PaneRegistryTests.Descriptor(Bazaar.Contracts.Panes.PaneKinds.Dashboard, """
                {"sections":[{"title":"Awaiting you","items":[{"label":"Approvals","value":2}]}]}
                """)),
            registry.Create(PaneRegistryTests.Descriptor("godot.scene-tree", "{\"name\":\"Main\"}")),
        };

        foreach (var pane in panes)
        {
            var window = new Window { Content = registry.CreateView(pane), Width = 800, Height = 600 };
            window.Show();

            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Kanban_view_shows_column_counts_and_blocked_marking()
    {
        var pane = new KanbanPaneViewModel(PaneRegistryTests.Descriptor(
            "bazaar.kanban",
            "{\"cards\":[{\"id\":\"0196a6f0-0000-7000-8000-000000000001\",\"title\":\"Schema\",\"state\":\"ready\",\"unfinishedBlockerIds\":[\"0196a6f0-0000-7000-8000-000000000009\"],\"blockerTitles\":[\"Other\"]}]}"));

        var view = TestPanes.CreateRegistry().CreateView(pane);
        var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

        // The lane names its column and shows the count beside it; a blocked card carries a "Blocked" pill under its title.
        Assert.Contains("Ready", texts);
        Assert.Contains("1", texts);
        Assert.Contains("Schema", texts);
        Assert.Contains("Blocked", texts);
        Assert.Contains(view.GetLogicalDescendants().OfType<Border>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Schema, blocked");
    }

    [AvaloniaFact]
    public void Kanban_view_lays_all_five_columns_side_by_side_without_overlap()
    {
        var pane = new KanbanPaneViewModel(PaneRegistryTests.Descriptor("bazaar.kanban", "{\"cards\":[]}"));
        var window = new Window { Content = TestPanes.CreateRegistry().CreateView(pane), Width = 900, Height = 500 };
        window.Show();
        window.UpdateLayout();

        var headers = window.GetLogicalDescendants().OfType<TextBlock>()
            .Where(t => t.Text is "Backlog" or "Ready" or "In progress" or "Review" or "Done")
            .ToList();
        Assert.Equal(5, headers.Count);
        var lefts = headers.Select(h => Avalonia.VisualExtensions.TranslatePoint(h, new Avalonia.Point(0, 0), window)!.Value.X).OrderBy(x => x).ToList();
        for (int k = 1; k < lefts.Count; k++)
        {
            Assert.True(lefts[k] - lefts[k - 1] >= 100, $"Column {k} starts {lefts[k] - lefts[k - 1]} px after the previous one.");
        }

        // Lanes keep their width (doc 100 section 4) and the board scrolls sideways when they are wider than the pane: scrolled to the
        // end, the last lane's header is inside the viewport.
        var board = Assert.Single(window.GetLogicalDescendants().OfType<KanbanBoardView>());
        board.Scroll.Offset = new Avalonia.Vector(board.Scroll.Extent.Width - board.Scroll.Viewport.Width, 0);
        window.UpdateLayout();
        var done = headers.Single(h => h.Text == "Done");
        var doneLeft = Avalonia.VisualExtensions.TranslatePoint(done, new Avalonia.Point(0, 0), board.Scroll)!.Value.X;
        Assert.True(doneLeft >= 0 && doneLeft + done.Bounds.Width <= board.Scroll.Viewport.Width, $"Done starts at {doneLeft} px in a {board.Scroll.Viewport.Width} px viewport.");
        window.Close();
    }

    [AvaloniaFact]
    public void A_pane_body_is_held_inside_the_height_it_is_given()
    {
        var tall = new ScrollViewer { Content = new Border { Height = 5000 } };
        var window = new Window { Content = Bazaar.Client.Panes.Avalonia.AvaloniaPaneViews.WithTitle("Chats", tall), Width = 400, Height = 300 };
        window.Show();
        window.UpdateLayout();

        Assert.True(tall.Bounds.Height <= 300, $"The body is {tall.Bounds.Height} px tall in a 300 px window.");
        window.Close();
    }
}
