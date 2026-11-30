using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Presence.Abstractions;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Presence.Tests;

/// <summary>The Presence pane lists the held rows, and shows an explicit not-connected state when the head has no presence source.</summary>
public class PresencePaneTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static WirePresenceRow Row(Guid agent, string presence) => new(
        agent, 1, "available", [], presence, "idle", null, null, null, _at, _at);

    private static PaneDescriptor Descriptor() => new(PaneKinds.Presence, "Presence", string.Empty, JsonSerializer.SerializeToElement(new { }));

    private sealed class FixedView(params WirePresenceRow[] rows) : IAgentPresenceView
    {
        public WirePresenceRow? TryGetRow(Guid agentId) => rows.FirstOrDefault(r => r.AgentId == agentId);

        public IReadOnlyList<WirePresenceRow> All => rows;

        public event Action<Guid>? Changed
        {
            add { }
            remove { }
        }
    }

    [Fact]
    public void Without_a_source_the_pane_says_not_connected_and_shows_no_rows()
    {
        var pane = new PresencePaneViewModel(null);

        Assert.Equal(PresencePaneViewModel.NotConnected, pane.StatusText);
        Assert.Empty(pane.Rows);
    }

    [Fact]
    public void A_connected_source_with_no_agents_says_so()
    {
        var pane = new PresencePaneViewModel(new FixedView());

        Assert.Equal(PresencePaneViewModel.NoAgents, pane.StatusText);
        Assert.Empty(pane.Rows);
    }

    [Fact]
    public void A_connected_source_shows_its_rows()
    {
        var agent = Guid.NewGuid();
        var pane = new PresencePaneViewModel(new FixedView(Row(agent, "thinking")));

        Assert.Null(pane.StatusText);
        Assert.Equal(agent, Assert.Single(pane.Rows).AgentId);
    }

    [AvaloniaFact]
    public void The_registered_pane_builds_one_row_per_agent_with_the_chip_label()
    {
        var agent = Guid.NewGuid();
        var registry = PaneRegistry.Compose(PresencePanes.Modules, new PaneModuleContext().With<IAgentPresenceView>(new FixedView(Row(agent, "thinking"))));

        var pane = registry.Create(Descriptor());
        Assert.True(registry.TryBuildView(pane, out var view));
        var panel = Assert.IsType<StackPanel>(view);
        var line = Assert.IsType<TextBlock>(Assert.Single(panel.Children));
        Assert.Equal($"{agent:D}: thinking", line.Text);
    }

    [AvaloniaFact]
    public void Without_a_source_the_registered_pane_shows_the_not_connected_text()
    {
        var registry = PaneRegistry.Compose(PresencePanes.Modules);

        var pane = registry.Create(Descriptor());
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.Equal(PresencePaneViewModel.NotConnected, Assert.IsType<TextBlock>(Assert.Single(Assert.IsType<StackPanel>(view).Children)).Text);
    }
}
