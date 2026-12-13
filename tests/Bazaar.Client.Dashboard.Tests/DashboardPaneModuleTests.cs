using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Dashboard.Tests;

public class DashboardPaneModuleTests
{
    private const string _model = """
        {"sections":[
          {"title":"Unread and mentions","items":[{"label":"Unread GCs","value":3},{"label":"Unread messages","value":9}]},
          {"title":"Awaiting you","items":[{"label":"Approvals pending","value":"2"}]}
        ]}
        """;

    [Fact]
    public void Registers_the_dashboard_kind_and_builds_its_view_model()
    {
        var registry = new PaneRegistry();

        new DashboardPaneModule().Register(registry, new PaneModuleContext());

        Assert.Equal([PaneKinds.Dashboard], registry.Kinds);
        var pane = Assert.IsType<DashboardPaneViewModel>(registry.Create(Descriptor(_model)));
        Assert.Equal(2, pane.Sections.Count);
    }

    [Fact]
    public void Module_id_is_the_dashboard_kind()
    {
        Assert.Equal(PaneKinds.Dashboard, new DashboardPaneModule().Id);
    }

    [Fact]
    public void Opening_a_queue_item_shows_its_pane_through_the_heads_navigator()
    {
        var navigator = new Navigator();
        var registry = new PaneRegistry();
        new DashboardPaneModule().Register(registry, new PaneModuleContext().With<IPaneNavigator>(navigator));
        var pane = Assert.IsType<DashboardPaneViewModel>(registry.Create(Descriptor(_model)));

        Assert.True(pane.Open(new WaitingItem(WaitingKind.Review, "a pull request", "Ada")));
        Assert.False(pane.Open(new WaitingItem(WaitingKind.Approval, "the staging deploy", "Charles")));

        Assert.Equal([PaneKinds.PullRequests], navigator.Shown);
    }

    [AvaloniaFact]
    public void View_leads_with_the_queue_then_the_calm_sections()
    {
        var pane = new DashboardPaneViewModel(Descriptor(_model));

        var texts = DashboardPaneView.Create(pane).GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text ?? string.Empty).ToArray();

        Assert.Equal(["Waiting on you", "2", "2 approvals are waiting for your answer", "While you were away", "9 unread", "9 unread messages in 3 chats."], texts);
    }

    [AvaloniaFact]
    public void Registry_view_puts_the_pane_title_above_the_dashboard_body_and_exposes_the_queue()
    {
        var registry = new PaneRegistry();
        new DashboardPaneModule().Register(registry, new PaneModuleContext());

        var view = registry.CreateView(registry.Create(Descriptor(_model)));

        var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
        Assert.Equal("Start", texts[0]);
        Assert.Contains("Waiting on you", texts);
        Assert.Equal(1, DashboardPaneView.SelectionOf(view)!.Count);
        Assert.Null(DashboardPaneView.SelectionOf(new Border()));
    }

    private static PaneDescriptor Descriptor(string json) =>
        new(PaneKinds.Dashboard, "Start", string.Empty, JsonElement.Parse(json));

    private sealed class Navigator : IPaneNavigator
    {
        public List<string> Shown { get; } = [];

        public bool Show(string paneKind)
        {
            Shown.Add(paneKind);
            return true;
        }
    }
}
