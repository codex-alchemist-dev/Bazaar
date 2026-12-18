using Avalonia.Headless.XUnit;
using Bazaar.Client.Core.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Windows.Tests;

/// <summary>The Windows head places its panes through the layout document, with the first-party registry supplying them (doc 41 section 4.12).</summary>
public sealed class WindowsLayoutTests
{
    [AvaloniaFact]
    public void Without_a_user_file_the_default_layout_tabs_the_registered_panes()
    {
        var registry = FirstPartyPanes.CreateRegistry(WindowsModules.Create());
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var result = WindowsLayout.Build(registry, dir, new Bazaar.Client.Abstractions.Panes.PaneModelFeeds(), _ => { });

            Assert.NotNull(result.View);
            Assert.Equal(PaneKinds.Dashboard, result.FirstKind);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [AvaloniaFact]
    public void Default_tabs_carry_every_composed_pane_except_those_that_need_a_selection()
    {
        var registry = FirstPartyPanes.CreateRegistry(WindowsModules.Create());

        var kinds = WindowsLayout.DefaultKinds(registry);

        // Doc 100 section 2: the panes' default order is the dashboard, the board, the constellation and the vault, then the rest.
        Assert.Equal([PaneKinds.Dashboard, PaneKinds.Kanban, PaneKinds.Constellation, PaneKinds.VaultSearch], kinds.Take(4));
        // The GC pane is the rail and the chat column beside the tabs, never a tab of its own (doc 41 section 4.9).
        Assert.DoesNotContain(WindowsLayout.ChatKind, kinds);
        Assert.Equal(kinds.Length, kinds.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("git.prs", kinds);
        Assert.Contains(PaneKinds.Hive, kinds);
        Assert.Contains(PaneKinds.Settings, kinds);
    }

    [AvaloniaFact]
    public void A_user_layout_file_replaces_the_default()
    {
        var registry = FirstPartyPanes.CreateRegistry(WindowsModules.Create());
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(
                Path.Combine(dir, "layout.json"),
                """{"schemaVersion":1,"name":"Mine","slots":[{"deviceClass":"*","display":"*","posture":"*","root":{"paneKind":"bazaar.constellation"}}]}""");

            var result = WindowsLayout.Build(registry, dir, new Bazaar.Client.Abstractions.Panes.PaneModelFeeds(), _ => { });

            Assert.Equal(PaneKinds.Constellation, result.FirstKind);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
