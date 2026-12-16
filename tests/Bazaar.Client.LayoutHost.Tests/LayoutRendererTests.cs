using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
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
    public void A_tab_body_leaves_out_the_title_its_tab_already_shows_and_a_lone_pane_keeps_it()
    {
        // Doc 100 section 2: the strip names each tab's pane, so the body below does not repeat it (doc 101 section 1.1, plain copy).
        var registry = Registry([]);
        registry.Register("bazaar.vault-search", d => new Vm(d.Kind, d.Title));
        var tabs = new LayoutRenderer(registry).Render(new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane("bazaar.vault-search", "one")]));
        var body = (Control)tabs.GetLogicalChildren().OfType<ContentControl>().Single().Content!;
        Assert.DoesNotContain("Vault", Texts(body));
        Assert.Single(Texts(tabs), t => t == "Vault");

        // A pane placed on its own has no strip to name it, so its title stays above the body.
        var lone = new LayoutRenderer(registry).Render(new PlacedNode(PlacedKind.Row, null, null, null, [Pane("bazaar.vault-search")]));
        Assert.Contains("Vault", Texts(lone));
    }

    [Theory]
    [InlineData("git.prs", "Pull requests")]
    [InlineData("git.pr", "Pull request")]
    [InlineData("git.diff", "Diff")]
    [InlineData("git.view", "Repository")]
    [InlineData("acme.release-notes", "Release notes")]
    public void Git_panes_have_plain_tab_titles_and_an_unknown_kind_is_spelled_out(string kind, string title) =>
        Assert.Equal(title, PaneTitles.For(kind));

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
        Assert.Equal(["Ok", "Vault"], tabs.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == LayoutRenderer.TabName).Select(b => ((StackPanel)b.Content!).Children.OfType<TextBlock>().Single().Text));
    }

    [AvaloniaFact]
    public void Known_pane_kinds_get_their_line_icon_and_unknown_kinds_none()
    {
        var registry = Registry([]);
        foreach (string kind in new[] { PaneKinds.Dashboard, PaneKinds.Kanban, PaneKinds.Terminal })
        {
            registry.Register(kind, d => new Vm(d.Kind, d.Title));
        }

        var tabs = new LayoutRenderer(registry).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane(PaneKinds.Dashboard), Pane(PaneKinds.Kanban), Pane(PaneKinds.Terminal), Pane("k.ok")]));

        IconKind?[] icons = [.. TabButtons(tabs).Select(b => ((StackPanel)b.Content!).Children.OfType<BazaarIcon>().SingleOrDefault()?.Kind)];
        Assert.Equal([IconKind.Dashboard, IconKind.Board, IconKind.Terminal, null], icons);
        Assert.All(TabButtons(tabs).SelectMany(b => ((StackPanel)b.Content!).Children.OfType<BazaarIcon>()), icon => Assert.True(icon.IsDecorative));
    }

    [Theory]
    [InlineData("bazaar.gc", IconKind.Chat)]
    [InlineData("bazaar.constellation", IconKind.Constellation)]
    [InlineData("bazaar.vault-search", IconKind.Vault)]
    [InlineData("bazaar.settings", IconKind.Settings)]
    [InlineData("bazaar.calendar", IconKind.Schedule)]
    [InlineData("bazaar.ryusei-schedule", IconKind.Schedule)]
    [InlineData("bazaar.roadmap", IconKind.Roadmap)]
    [InlineData("bazaar.ryusei-workday", IconKind.Workday)]
    [InlineData("bazaar.skills", IconKind.Skills)]
    [InlineData("bazaar.pull-requests", IconKind.PullRequest)]
    public void Pane_kinds_map_to_the_doc_100_icons(string kind, IconKind expected)
    {
        Assert.Equal(expected, PaneIcons.For(kind));
    }

    [Fact]
    public void A_kind_with_no_fitting_icon_has_none()
    {
        Assert.Null(PaneIcons.For("bazaar.health"));
        Assert.Null(PaneIcons.For(null));
    }

    [AvaloniaFact]
    public void The_selected_tab_alone_carries_the_selected_class_and_the_underline()
    {
        var tabs = new LayoutRenderer(Registry([])).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane("k.ok", "a"), Pane("k.ok", "b"), Pane("k.ok", "c")]));

        Assert.True(LayoutRenderer.TrySelectTab(tabs, 1));

        var buttons = TabButtons(tabs);
        Assert.Equal([false, true, false], buttons.Select(b => b.Classes.Contains(LayoutRenderer.SelectedClass)));
        Assert.Equal([false, true, false], buttons.Select(b => Underline(b).IsVisible));
    }

    [AvaloniaFact]
    public void The_chosen_tab_is_scrolled_into_view_and_the_clipped_edges_fade()
    {
        var tabs = new LayoutRenderer(Registry([])).Render(
            new PlacedNode(PlacedKind.Tabs, null, null, null, [.. Enumerable.Range(0, 30).Select(i => Pane("k.ok", "t" + i))]));
        var window = new Window { Width = 600, Height = 400, Content = tabs };
        window.Show();
        window.UpdateLayout();
        var scroll = tabs.GetLogicalDescendants().OfType<ScrollViewer>().First(v => v.Content is StackPanel { Orientation: Avalonia.Layout.Orientation.Horizontal });
        var (start, end) = Fades(tabs);
        Assert.False(start.IsVisible);
        Assert.True(end.IsVisible);

        Assert.True(LayoutRenderer.TrySelectTab(tabs, 29));
        window.UpdateLayout();

        Assert.True(scroll.Offset.X > 0);
        Avalonia.Rect shown = TabButtons(tabs)[29].Bounds;
        Avalonia.Point origin = Avalonia.VisualExtensions.TranslatePoint(TabButtons(tabs)[29], default, scroll)!.Value;
        Assert.True(origin.X >= 0 && origin.X + shown.Width <= scroll.Viewport.Width + 0.5, $"tab at {origin.X}, viewport {scroll.Viewport.Width}");
        Assert.True(start.IsVisible);
        Assert.False(end.IsVisible);

        Assert.True(LayoutRenderer.TrySelectTab(tabs, 0));
        window.UpdateLayout();
        Assert.Equal(0, scroll.Offset.X);
        window.Close();
    }

    [AvaloniaFact]
    public void A_pane_sits_flush_with_no_card_border_or_radius()
    {
        var tabs = new LayoutRenderer(Registry([])).Render(new PlacedNode(PlacedKind.Tabs, null, null, null, [Pane("k.ok", "a")]));
        var text = tabs.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "pane:k.ok");

        // The registry's pane view (title over body) is the wrapper's child; the wrapper is the nearest border above it.
        var wrapper = text.GetLogicalAncestors().OfType<Border>().First();
        Assert.Equal(default, wrapper.BorderThickness);
        Assert.Equal(default, wrapper.CornerRadius);
        Assert.Null(wrapper.Background);
        Assert.Equal(default, wrapper.Margin);
    }

    private static List<Button> TabButtons(Control tabs) =>
        [.. tabs.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == LayoutRenderer.TabName)];

    private static Border Underline(Button button) => ((Grid)button.Parent!).Children.OfType<Border>().Single();

    // The two gradient borders over the strip's ends: start then end.
    private static (Border Start, Border End) Fades(Control tabs)
    {
        var fades = tabs.GetLogicalDescendants().OfType<Border>().Where(b => b.Background is Avalonia.Media.LinearGradientBrush || (!b.IsHitTestVisible && b.Child is null)).ToList();
        return (fades.Single(f => f.HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Left), fades.Single(f => f.HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Right));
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
