using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Layout;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.LayoutHost.Tests;

public class HeadLayoutTests
{
    private sealed record Vm(string Kind, string Title) : IPaneViewModel;

    private static PaneRegistry Registry(params string[] kinds)
    {
        var registry = new PaneRegistry(_ => { });
        foreach (string kind in kinds)
        {
            registry.Register(kind, d => new Vm(d.Kind, d.Title));
        }

        registry.RegisterView<Vm>(vm => new TextBlock { Text = "pane:" + vm.Kind });
        return registry;
    }

    private static IEnumerable<string> Texts(Control root) =>
        root.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty);

    private static LayoutDocument Parse(string json) => LayoutValidator.Validate(json).Document!;

    [Fact]
    public void The_default_keeps_only_registered_kinds_in_order()
    {
        var doc = HeadLayout.DefaultDocument(["a", "missing", "b", "a"], k => k != "missing")!;

        PlacedNode root = LayoutSelection.Place(doc, null, "desktop", "single", "unfolded", _ => true)!;
        Assert.Equal(PlacedKind.Tabs, root.Kind);
        Assert.Equal(["a", "b"], root.Children.Select(c => c.PaneKind));
    }

    [Fact]
    public void The_default_is_null_when_no_kind_is_registered() =>
        Assert.Null(HeadLayout.DefaultDocument(["x"], _ => false));

    [AvaloniaFact]
    public void The_head_builds_a_placement_and_view_from_the_default()
    {
        var result = HeadLayout.Build(Registry("a", "b"), null, ["a", "b"]);

        Assert.NotNull(result.View);
        Assert.Equal("a", result.FirstKind);
        Assert.Equal(PlacedKind.Tabs, result.Placement!.Root!.Kind);
        var tabs = Assert.Single(result.View!.GetLogicalDescendants().OfType<TabControl>());
        Assert.Equal(2, tabs.ItemCount);
    }

    [AvaloniaFact]
    public void Without_a_layout_the_head_falls_back_to_its_pager()
    {
        var result = HeadLayout.Build(Registry("a"), null, ["not-registered"]);

        Assert.Null(result.View);
        Assert.Null(result.FirstKind);
    }

    [AvaloniaFact]
    public void An_unknown_kind_in_the_users_layout_becomes_a_placeholder()
    {
        var user = Parse("""
            {"schemaVersion":1,"name":"Mine","slots":[{"deviceClass":"*","display":"*","posture":"*",
              "root":{"container":"column","children":[{"paneKind":"a"},{"paneKind":"nobody.ships.this"}]}}]}
            """);

        var result = HeadLayout.Build(Registry("a"), user, []);

        Assert.NotNull(result.View);
        Assert.Contains("pane:a", Texts(result.View!));
        Assert.Contains(result.View!.GetLogicalDescendants().OfType<Border>(), b => b.Name == LayoutRenderer.PlaceholderName);
    }

    [AvaloniaFact]
    public void A_hidden_node_is_omitted()
    {
        var user = Parse("""
            {"schemaVersion":1,"name":"Mine","slots":[{"deviceClass":"*","display":"*","posture":"*",
              "root":{"container":"column","children":[{"paneKind":"a"},{"paneKind":"b","visibleWhen":"false"}]}}]}
            """);

        var result = HeadLayout.Build(Registry("a", "b"), user, []);

        Assert.Equal(["a"], result.Placement!.Root!.Children.Select(c => c.PaneKind));
        Assert.DoesNotContain("pane:b", Texts(result.View!));
    }

    [AvaloniaFact]
    public void An_invalid_user_file_is_ignored_and_reported()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(dir, HeadLayout.UserLayoutFileName);
            File.WriteAllText(path, "{ not json");
            var reports = new List<string>();

            Assert.Null(HeadLayout.LoadUserLayout(path, reports.Add));
            Assert.Single(reports);
            Assert.Null(HeadLayout.LoadUserLayout(Path.Combine(dir, "absent.json")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
