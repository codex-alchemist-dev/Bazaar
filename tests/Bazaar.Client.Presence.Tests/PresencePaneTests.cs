using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Presence.Abstractions;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Presence.Tests;

/// <summary>The Presence pane lists the held rows, redraws when the source changes, and shows an explicit not-connected state when the head has no presence source.</summary>
public class PresencePaneTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static WirePresenceRow Row(Guid agent, string presence) => new(
        agent, 1, "available", [], presence, "idle", null, null, null, _at, _at);

    private static PaneDescriptor Descriptor() => new(PaneKinds.Presence, "Presence", string.Empty, JsonSerializer.SerializeToElement(new { }));

    /// <summary>A source whose rows the test changes, then announces with <see cref="Raise"/>.</summary>
    private sealed class FakeView(params WirePresenceRow[] rows) : IAgentPresenceView
    {
        private readonly List<WirePresenceRow> _rows = [.. rows];

        public WirePresenceRow? TryGetRow(Guid agentId) => _rows.FirstOrDefault(r => r.AgentId == agentId);

        public IReadOnlyList<WirePresenceRow> All => _rows;

        public event Action<Guid>? Changed;

        public void Add(WirePresenceRow row)
        {
            _rows.Add(row);
        }

        public void Raise(Guid agentId) => Changed?.Invoke(agentId);

        public int Subscribers => Changed?.GetInvocationList().Length ?? 0;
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
        var pane = new PresencePaneViewModel(new FakeView());

        Assert.Equal(PresencePaneViewModel.NoAgents, pane.StatusText);
        Assert.Empty(pane.Rows);
    }

    [Fact]
    public void A_connected_source_shows_its_rows()
    {
        var agent = Guid.NewGuid();
        var pane = new PresencePaneViewModel(new FakeView(Row(agent, "thinking")));

        Assert.Null(pane.StatusText);
        Assert.Equal(agent, Assert.Single(pane.Rows).AgentId);
    }

    [Fact]
    public void A_source_change_raises_the_pane_changed_event_and_dispose_stops_it()
    {
        var source = new FakeView();
        var pane = new PresencePaneViewModel(source);
        var raised = 0;
        pane.Changed += (_, _) => raised++;

        source.Raise(Guid.NewGuid());
        Assert.Equal(1, raised);
        Assert.Equal(1, source.Subscribers);

        pane.Dispose();
        source.Raise(Guid.NewGuid());
        Assert.Equal(1, raised);
        Assert.Equal(0, source.Subscribers);
    }

    [AvaloniaFact]
    public void The_registered_pane_builds_one_row_per_agent_with_the_chip_label()
    {
        var agent = Guid.NewGuid();
        var registry = PaneRegistry.Compose(PresencePanes.Modules, new PaneModuleContext().With<IAgentPresenceView>(new FakeView(Row(agent, "thinking"))));

        var pane = registry.Create(Descriptor());
        Assert.True(registry.TryBuildView(pane, out var view));
        var panel = Assert.IsAssignableFrom<StackPanel>(view);
        var line = Assert.IsType<TextBlock>(Assert.Single(panel.Children));
        Assert.Equal($"{agent:D}: thinking", line.Text);
    }

    [AvaloniaFact]
    public void Without_a_source_the_registered_pane_shows_the_not_connected_text()
    {
        var registry = PaneRegistry.Compose(PresencePanes.Modules);

        var pane = registry.Create(Descriptor());
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.Equal(PresencePaneViewModel.NotConnected, Assert.IsType<TextBlock>(Assert.Single(Assert.IsAssignableFrom<StackPanel>(view).Children)).Text);
    }

    [AvaloniaFact]
    public void A_change_to_the_source_redraws_the_shown_pane_and_detaching_stops_it()
    {
        var agent = Guid.NewGuid();
        var source = new FakeView();
        var registry = PaneRegistry.Compose(PresencePanes.Modules, new PaneModuleContext().With<IAgentPresenceView>(source));
        var pane = registry.Create(Descriptor());
        Assert.True(registry.TryBuildView(pane, out var view));
        var panel = Assert.IsAssignableFrom<StackPanel>(view);

        var window = new Window { Content = panel };
        window.Show();
        Assert.Equal(PresencePaneViewModel.NoAgents, Assert.IsType<TextBlock>(Assert.Single(panel.Children)).Text);

        source.Add(Row(agent, "thinking"));
        source.Raise(agent);
        Assert.Equal($"{agent:D}: thinking", Assert.IsType<TextBlock>(Assert.Single(panel.Children)).Text);

        // Detached: the body stops listening, so a later change does not redraw it.
        window.Content = null;
        source.Add(Row(Guid.NewGuid(), "idle"));
        source.Raise(agent);
        Assert.Equal($"{agent:D}: thinking", Assert.IsType<TextBlock>(Assert.Single(panel.Children)).Text);
    }
}
