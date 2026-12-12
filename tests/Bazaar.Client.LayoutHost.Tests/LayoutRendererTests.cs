using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Layout;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.LayoutHost.Tests;

public class LayoutRendererTests
{

    private sealed record Vm(string Kind, string Title) : IPaneViewModel;

    private static PaneRegistry Registry(List<string> reports)
    {
        var registry = new PaneRegistry(reports.Add);
        registry.Register("k.ok", d => new Vm(d.Kind, d.Title));
        registry.Register("k.bad", _ => throw new InvalidOperationException("boom"));
        registry.RegisterView<Vm>(vm => new TextBlock { Text = "pane:" + vm.Kind });
        return registry;
    }

    private static PlacedNode Pane(string kind, string? id = null) => new(PlacedKind.Pane, kind, id, null, []);

    private static IEnumerable<string> Texts(Control root) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty);

    [AvaloniaFact]
    public void A_row_places_its_panes_side_by_side()
    {
        var root = (StackPanel)new LayoutRenderer(Registry([])).Render(new PlacedNode(PlacedKind.Row, null, null, null, [Pane("k.ok"), Pane("k.ok")]));

        Assert.Equal(Avalonia.Layout.Orientation.Horizontal, root.Orientation);
        Assert.Equal(2, Texts(root).Count(t => t == "pane:k.ok"));
    }

    [AvaloniaFact]
    public void A_column_and_a_stack_place_vertically()
    {
        var renderer = new LayoutRenderer(Registry([]));

        Assert.Equal(Avalonia.Layout.Orientation.Vertical, ((StackPanel)renderer.Render(new PlacedNode(PlacedKind.Column, null, null, null, []))).Orientation);
        Assert.Equal(Avalonia.Layout.Orientation.Vertical, ((StackPanel)renderer.Render(new PlacedNode(PlacedKind.Stack, null, null, null, []))).Orientation);
    }

    [AvaloniaFact]
    public void Tabs_get_one_tab_per_child_named_for_the_pane_kind_never_its_raw_id()
    {
        var tabs = new LayoutRenderer(Registry([])).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane("k.ok", "first"), Pane("bazaar.vault-search", "second")]));

        Assert.Equal(LayoutRenderer.TabsName, tabs.Name);
        Assert.Equal(["Ok", "Vault"], tabs.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == LayoutRenderer.TabName).Select(b => ((TextBlock)((StackPanel)b.Content!).Children[0]).Text));
    }

    [AvaloniaFact]
    public async Task Refreshing_a_kind_rebuilds_the_live_pane_with_the_servers_newer_model()
    {
        var registry = new PaneRegistry();
        registry.Register("k.live", d => new Vm(d.Kind, d.Model.GetRawText()));
        registry.RegisterView<Vm>(vm => new TextBlock { Text = vm.Title });
        var served = 0;
        var refresh = new Bazaar.Client.Abstractions.Panes.PaneRefresh();
        var view = new LayoutRenderer(
            registry,
            emptyModel: _ => JsonElement.Parse("""{"state":"empty"}"""),
            liveModel: _ => Task.FromResult(JsonElement.Parse($$"""{"n":{{++served}}}""")),
            refresh: refresh).Render(Pane("k.live"));

        await WaitForAsync(view, """{"n":1}""");
        await refresh.RefreshAsync("k.live");
        await WaitForAsync(view, """{"n":2}""");

        Assert.Contains("""{"n":2}""", Texts(view));
    }

    private static async Task WaitForAsync(Avalonia.Controls.Control view, string text)
    {
        for (int i = 0; i < 50 && !Texts(view).Contains(text); i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
    }

    [AvaloniaFact]
    public async Task A_pane_with_a_server_feed_opens_at_once_and_is_rebuilt_with_the_servers_model()
    {
        var registry = new PaneRegistry();
        registry.Register("k.live", d => new Vm(d.Kind, d.Model.GetRawText()));
        registry.RegisterView<Vm>(vm => new TextBlock { Text = vm.Title });
        var gate = new TaskCompletionSource<JsonElement>();
        var view = new LayoutRenderer(
            registry,
            emptyModel: _ => JsonElement.Parse("""{"state":"empty"}"""),
            liveModel: kind => kind == "k.live" ? gate.Task : null).Render(Pane("k.live"));

        Assert.Contains("""{"state":"empty"}""", Texts(view));

        gate.SetResult(JsonElement.Parse("""{"state":"live"}"""));
        for (int i = 0; i < 50 && !Texts(view).Contains("""{"state":"live"}"""); i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        Assert.Contains("""{"state":"live"}""", Texts(view));
    }

    [AvaloniaFact]
    public void Many_tabs_sit_in_a_strip_that_scrolls_sideways()
    {
        var tabs = new LayoutRenderer(Registry([])).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [.. Enumerable.Range(0, 40).Select(i => Pane("k.ok", "t" + i))]));

        var scroll = tabs.GetLogicalDescendants().OfType<ScrollViewer>().First(v => v.Content is StackPanel { Orientation: Avalonia.Layout.Orientation.Horizontal });
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden, scroll.HorizontalScrollBarVisibility);
        Assert.Equal(40, tabs.GetLogicalDescendants().OfType<Button>().Count(b => b.Name == LayoutRenderer.TabName));
    }

    [AvaloniaFact]
    public void Choosing_tabs_again_and_again_never_re_parents_a_pane()
    {
        var tabs = new LayoutRenderer(Registry([])).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane("k.ok", "first"), Pane("k.ok", "second")]));
        var buttons = tabs.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == LayoutRenderer.TabName).ToList();

        foreach (var button in new[] { buttons[0], buttons[1], buttons[0], buttons[0], buttons[1] })
        {
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }

        Assert.Equal(2, buttons.Count);
    }

    [AvaloniaFact]
    public void A_command_can_bring_a_pane_tab_forward_and_the_strip_stays()
    {
        var registry = Registry([]);
        registry.Register("k.other", d => new Vm(d.Kind, d.Title));
        var tabs = new LayoutRenderer(registry).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane("k.ok", "first"), Pane("k.other", "second")]));
        var body = tabs.GetLogicalChildren().OfType<ContentControl>().Single();
        Assert.Contains("pane:k.ok", Texts((Control)body.Content!));

        Assert.True(LayoutRenderer.TrySelect(tabs, "k.other"));
        Assert.Contains("pane:k.other", Texts((Control)body.Content!));
        Assert.Equal(2, tabs.GetLogicalDescendants().OfType<Button>().Count(b => b.Name == LayoutRenderer.TabName));

        Assert.False(LayoutRenderer.TrySelect(tabs, "k.none"));
        Assert.Contains("pane:k.other", Texts((Control)body.Content!));
    }

    [AvaloniaFact]
    public void Tabs_are_selected_by_index_and_stepped_with_wrap_for_the_key_layer()
    {
        var registry = Registry([]);
        registry.Register("k.b", d => new Vm(d.Kind, d.Title));
        registry.Register("k.c", d => new Vm(d.Kind, d.Title));
        var tabs = new LayoutRenderer(registry).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane("k.ok", "first"), Pane("k.b", "second"), Pane("k.c", "third")]));
        var body = tabs.GetLogicalChildren().OfType<ContentControl>().Single();

        Assert.Equal(3, LayoutRenderer.TabCount(tabs));
        Assert.Equal(0, LayoutRenderer.SelectedTab(tabs));

        Assert.True(LayoutRenderer.TrySelectTab(tabs, 2));
        Assert.Equal(2, LayoutRenderer.SelectedTab(tabs));
        Assert.Contains("pane:k.c", Texts((Control)body.Content!));

        Assert.True(LayoutRenderer.TryStepTab(tabs, 1));
        Assert.Equal(0, LayoutRenderer.SelectedTab(tabs));
        Assert.True(LayoutRenderer.TryStepTab(tabs, -1));
        Assert.Equal(2, LayoutRenderer.SelectedTab(tabs));
        Assert.True(LayoutRenderer.TryStepTab(tabs, -4));
        Assert.Equal(1, LayoutRenderer.SelectedTab(tabs));

        Assert.False(LayoutRenderer.TrySelectTab(tabs, 3));
        Assert.False(LayoutRenderer.TrySelectTab(tabs, -1));
        Assert.Equal(1, LayoutRenderer.SelectedTab(tabs));
        Assert.Single(tabs.GetLogicalDescendants().OfType<Button>(), b => b.Classes.Contains(LayoutRenderer.SelectedClass));
    }

    [AvaloniaFact]
    public void A_layout_without_tabs_reports_none()
    {
        var pane = new LayoutRenderer(Registry([])).Render(Pane("k.ok", "only"));

        Assert.Equal(0, LayoutRenderer.TabCount(pane));
        Assert.Equal(-1, LayoutRenderer.SelectedTab(pane));
        Assert.False(LayoutRenderer.TryStepTab(pane, 1));
    }

    [AvaloniaFact]
    public void An_unknown_pane_kind_becomes_a_placeholder_for_that_node_only()
    {
        var root = new LayoutRenderer(Registry([])).Render(
            new PlacedNode(PlacedKind.Row, null, null, null, [Pane("k.ok"), new PlacedNode(PlacedKind.Placeholder, "k.gone", null, null, [])]));

        Assert.Single(root.GetLogicalDescendants().OfType<Border>(), b => b.Name == LayoutRenderer.PlaceholderName);
        Assert.Contains("pane:k.ok", Texts(root));
    }

    [AvaloniaFact]
    public void A_pane_that_throws_is_reported_and_replaced_by_a_placeholder_while_siblings_survive()
    {
        var reports = new List<string>();
        var root = new LayoutRenderer(Registry(reports), reports.Add).Render(
            new PlacedNode(PlacedKind.Column, null, null, null, [Pane("k.bad"), Pane("k.ok")]));

        Assert.Single(root.GetLogicalDescendants().OfType<Border>(), b => b.Name == LayoutRenderer.PlaceholderName);
        Assert.Contains("pane:k.ok", Texts(root));
        Assert.Contains(reports, r => r.Contains("k.bad", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void Pane_config_reaches_the_descriptor_model()
    {
        JsonElement? seen = null;
        var registry = new PaneRegistry();
        registry.Register("k.cfg", d =>
        {
            seen = d.Model;
            return new Vm(d.Kind, d.Title);
        });
        JsonElement config = JsonElement.Parse("""{"pageSize":25}""");

        new LayoutRenderer(registry).Render(new PlacedNode(PlacedKind.Pane, "k.cfg", "p1", config, []));

        Assert.Equal(25, seen!.Value.GetProperty("pageSize").GetInt32());
    }
}
