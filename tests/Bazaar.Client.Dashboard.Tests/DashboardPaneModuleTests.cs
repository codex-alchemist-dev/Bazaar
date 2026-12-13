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
    public void Before_the_key_layer_exists_a_queue_item_shows_its_installed_pane_through_the_heads_navigator()
    {
        var navigator = new Navigator();
        var reports = new List<string>();
        var registry = new PaneRegistry();
        registry.Register(PaneKinds.PullRequests, descriptor => new DashboardPaneViewModel(descriptor));
        new DashboardPaneModule().Register(registry, new PaneModuleContext(reports.Add).With<IPaneNavigator>(navigator));
        var pane = Assert.IsType<DashboardPaneViewModel>(registry.Create(Descriptor(_model)));

        Assert.True(pane.Open(new WaitingItem(WaitingKind.Review, "a pull request", "Ada")));
        // The Approvals pane is not installed here (it is the phone's), so nothing opens and the log says why.
        Assert.False(pane.Open(new WaitingItem(WaitingKind.Approval, "the staging deploy", "Charles")));

        Assert.Equal([PaneKinds.PullRequests], navigator.Shown);
        Assert.Equal(["No pane in this client shows approvals"], reports);
    }

    [Fact]
    public void A_row_runs_the_key_it_shows_through_the_key_layer_and_a_row_nothing_opens_says_so_in_the_status_bar()
    {
        // Doc 100 section 4: each row drills "into its pane or chat"; doc 101 section 1.1: the row shows "the key that acts on it".
        var navigator = new Navigator();
        var ran = new List<string>();
        var notices = new List<string>();
        var drill = new DashboardDrill();
        drill.Bind(keys => { ran.Add(keys); return true; }, notices.Add);
        var registry = new PaneRegistry();
        registry.Register(PaneKinds.PullRequests, descriptor => new DashboardPaneViewModel(descriptor));
        new DashboardPaneModule().Register(registry, new PaneModuleContext().With<IPaneNavigator>(navigator).With(drill));
        var pane = Assert.IsType<DashboardPaneViewModel>(registry.Create(Descriptor(_model)));

        // A mention runs unread (the first chat with unread messages); a review runs pulls; a decision runs council, even with no
        // Council pane here, because the key layer answers a key nothing runs with its own notice.
        Assert.True(pane.Open(new WaitingItem(WaitingKind.Mention, "#design", "Ada")));
        Assert.True(pane.Open(new WaitingItem(WaitingKind.Review, "a pull request", "Ada")));
        Assert.True(pane.Open(new WaitingItem(WaitingKind.Decision, "the theme", Count: 2, IsCount: true)));
        Assert.True(pane.Open(new WaitingItem(WaitingKind.Other, "the release", KeysOverride: "ryuseifuda")));
        Assert.Equal(["unread", "pulls", "council", "ryuseifuda"], ran);

        // Approvals, account requests and Psych Ward stays have no key and no pane in this client: the status bar says so.
        Assert.False(pane.Open(new WaitingItem(WaitingKind.Approval, "the staging deploy", "Charles")));
        Assert.False(pane.Open(new WaitingItem(WaitingKind.Account, "GitHub", "Ada")));
        Assert.False(pane.Open(new WaitingItem(WaitingKind.Ward, "a loop-guard trip", "Charles")));
        Assert.Equal(
            ["No pane in this client shows approvals", "No pane in this client shows account requests", "No pane in this client shows the Psych Ward"],
            notices);
        Assert.Empty(navigator.Shown);
    }

    [Fact]
    public void A_key_no_command_has_now_falls_back_to_the_installed_pane_or_the_notice()
    {
        // A remap moved "pulls" and "council" (or the key layer is not attached yet): the key layer runs nothing and says so.
        var navigator = new Navigator();
        var notices = new List<string>();
        var drill = new DashboardDrill();
        drill.Bind(_ => false, notices.Add);
        var registry = new PaneRegistry();
        registry.Register(PaneKinds.PullRequests, descriptor => new DashboardPaneViewModel(descriptor));
        new DashboardPaneModule().Register(registry, new PaneModuleContext().With<IPaneNavigator>(navigator).With(drill));
        var pane = Assert.IsType<DashboardPaneViewModel>(registry.Create(Descriptor(_model)));

        Assert.True(pane.Open(new WaitingItem(WaitingKind.Review, "a pull request", "Ada")));
        Assert.False(pane.Open(new WaitingItem(WaitingKind.Decision, "the theme", "Ada")));

        Assert.Equal([PaneKinds.PullRequests], navigator.Shown);
        Assert.Equal(["No pane in this client shows Council decisions"], notices);
    }

    [Fact]
    public void An_approval_opens_the_approvals_pane_where_it_is_installed()
    {
        var navigator = new Navigator();
        var drill = new DashboardDrill();
        drill.Bind(_ => true, _ => Assert.Fail("No notice expected."));
        var registry = new PaneRegistry();
        registry.Register(PaneKinds.Approvals, descriptor => new DashboardPaneViewModel(descriptor));
        new DashboardPaneModule().Register(registry, new PaneModuleContext().With<IPaneNavigator>(navigator).With(drill));
        var pane = Assert.IsType<DashboardPaneViewModel>(registry.Create(Descriptor(_model)));

        Assert.True(pane.Open(new WaitingItem(WaitingKind.Approval, "the staging deploy", "Charles")));
        Assert.Equal([PaneKinds.Approvals], navigator.Shown);
    }

    [AvaloniaFact]
    public void Enter_and_a_click_on_a_queue_row_run_its_key()
    {
        var ran = new List<string>();
        var drill = new DashboardDrill();
        drill.Bind(keys => { ran.Add(keys); return true; }, _ => { });
        var registry = new PaneRegistry();
        new DashboardPaneModule().Register(registry, new PaneModuleContext().With(drill));
        var view = registry.CreateView(registry.Create(Descriptor("""
            {"sections":[],"waiting":[{"kind":"mention","subject":"#design","actor":"Ada"},{"kind":"review","subject":"the theme pull request","actor":"Charles"}]}
            """)));
        var window = new Window { Content = view };
        window.Show();
        var selection = DashboardPaneView.SelectionOf(view)!;

        // The queue puts the review (waits on a review) before the mention (to read).
        selection.Select(0);
        selection.Activate();
        var second = view.GetLogicalDescendants().OfType<Control>().Where(c => c.Name == DashboardView.QueueRowName).ElementAt(1);
        second.RaiseEvent(new global::Avalonia.Input.TappedEventArgs(global::Avalonia.Input.InputElement.TappedEvent, null!));

        Assert.Equal(["pulls", "unread"], ran);
        window.Close();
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
