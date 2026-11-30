using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Kodo.Tests.Panes;

/// <summary>The Kodo Status and Fleet panes resolve in the registry, and show an explicit unavailable state when the head has no model.</summary>
public class KodoPanesTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private static PaneDescriptor Descriptor(string kind) => new(kind, kind, string.Empty, JsonSerializer.SerializeToElement(new { }));

    private static PaneRegistry Compose(PaneModuleContext? context = null) => PaneRegistry.Compose(KodoPanes.Modules, context);

    [Fact]
    public void Modules_are_the_status_and_fleet_panes_in_order()
    {
        Assert.Equal([PaneKinds.KodoStatus, PaneKinds.KodoFleet], KodoPanes.Modules.Select(module => module.Id));
    }

    [AvaloniaFact]
    public void Without_a_model_each_pane_shows_the_not_connected_text()
    {
        var registry = Compose();

        Assert.Equal(KodoPaneText.NotConnected, Assert.IsType<KodoStatusPane>(registry.Create(Descriptor(PaneKinds.KodoStatus))).UnavailableText);
        Assert.Equal(KodoPaneText.NotConnected, Assert.IsType<KodoFleetPane>(registry.Create(Descriptor(PaneKinds.KodoFleet))).UnavailableText);

        var status = registry.Create(Descriptor(PaneKinds.KodoStatus));
        Assert.True(registry.TryBuildView(status, out var view));
        var panel = Assert.IsType<StackPanel>(view);
        Assert.Equal(KodoPaneText.NotConnected, Assert.IsType<TextBlock>(Assert.Single(panel.Children)).Text);
    }

    [AvaloniaFact]
    public void With_models_the_panes_build_the_existing_status_and_fleet_views()
    {
        var status = new KodoStatusPaneViewModel(new KodoStreamSession(new FakeTimeProvider(_now)), new KodoAllPermissions());
        var fleet = new KodoFleetPaneViewModel(new FakeTimeProvider(_now), new KodoAllPermissions());
        var registry = Compose(new PaneModuleContext().With(status).With(fleet));

        var statusPane = registry.Create(Descriptor(PaneKinds.KodoStatus));
        Assert.Same(status, Assert.IsType<KodoStatusPane>(statusPane).Model);
        Assert.True(registry.TryBuildView(statusPane, out var statusView));
        Assert.IsType<KodoStatusView>(statusView);

        var fleetPane = registry.Create(Descriptor(PaneKinds.KodoFleet));
        Assert.Null(Assert.IsType<KodoFleetPane>(fleetPane).UnavailableText);
        Assert.True(registry.TryBuildView(fleetPane, out var fleetView));
        Assert.IsType<KodoFleetView>(fleetView);
    }
}
