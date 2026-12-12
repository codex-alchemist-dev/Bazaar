using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Core.Panes;
using Bazaar.Client.Gc;
using Bazaar.Client.Mobile;
using Bazaar.Client.RyuseiFuda;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Core.Tests.Panes;

public class PhoneKanbanPaneTests
{
    [AvaloniaFact]
    public void Gc_page_renders_the_empty_state_with_no_session()
    {
        var registry = Panes.TestPanes.CreateRegistry();
        var shell = new PhoneShell(registry, FirstPartyPanes.PhonePaneBodies(kind => GcPaneModule.PhoneBody(kind, registry)));
        var window = new Window { Content = shell, Width = 360, Height = 740 };
        window.Show();

        Assert.Contains("No group chat is connected.", ShownText(window));
    }

    [AvaloniaFact]
    public void Kanban_page_renders_the_board_with_no_snapshot()
    {
        var registry = Panes.TestPanes.CreateRegistry();
        var shell = new PhoneShell(registry, FirstPartyPanes.PhonePaneBodies(kind => RyuseiFudaPanes.PhoneBody(kind, registry)));
        var window = new Window { Content = shell, Width = 360, Height = 740 };
        window.Show();

        var texts = ShownText(window);
        Assert.Contains("RyuseiFuda · Board", texts);
        // Each lane names its column; an empty lane says so in words.
        Assert.Contains("Backlog", texts);
        Assert.Contains("Done", texts);
        Assert.Contains("No cards", texts);
        // The chat-name strip and peek edges label every page by its kind, so the placeholder check reads only the pager body.
        Assert.DoesNotContain(PaneKinds.Kanban, BodyText(shell));
    }

    [AvaloniaFact]
    public void Kanban_page_renders_the_guid_parsed_snapshot()
    {
        var model = JsonElement.Parse("""
            {"cards":[{"id":"0196a6f0-0000-7000-8000-000000000001","title":"Schema","state":"ready",
            "ownerAgentId":null,"unfinishedBlockerIds":["0196a6f0-0000-7000-8000-000000000009"],"blockerTitles":["Other"]}]}
            """);
        var registry = Panes.TestPanes.CreateRegistry();
        var shell = new PhoneShell(registry, FirstPartyPanes.PhonePaneBodies(kind => RyuseiFudaPanes.PhoneBody(kind, registry, model)));
        var window = new Window { Content = shell, Width = 360, Height = 740 };
        window.Show();

        var texts = ShownText(window);
        Assert.Contains("Ready", texts);
        Assert.Contains("Schema", texts);
        Assert.Contains("Blocked", texts);
    }

    [AvaloniaFact]
    public void Kanban_page_with_a_malformed_snapshot_falls_back_to_the_generic_view()
    {
        var model = JsonElement.Parse("""{"tasks":[]}""");
        var registry = Panes.TestPanes.CreateRegistry(report: _ => { });
        var shell = new PhoneShell(registry, FirstPartyPanes.PhonePaneBodies(kind => RyuseiFudaPanes.PhoneBody(kind, registry, model)));
        var window = new Window { Content = shell, Width = 360, Height = 740 };
        window.Show();

        Assert.DoesNotContain("Backlog", ShownText(window));
    }

    [Fact]
    public void Other_kinds_get_no_body_so_they_keep_the_placeholder()
    {
        var registry = Panes.TestPanes.CreateRegistry();
        var bodies = FirstPartyPanes.PhonePaneBodies(kind => RyuseiFudaPanes.PhoneBody(kind, registry));

        Assert.Null(bodies(PaneKinds.Dashboard));
    }

    private static List<string> ShownText(Window window) =>
        window.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();

    private static List<string> BodyText(PhoneShell shell) =>
        shell.Gestures.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
}
