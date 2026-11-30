using Bazaar.Client.Kodo.Panes;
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
    public void Without_a_head_model_each_pane_reads_the_shared_live_session()
    {
        var registry = Compose();

        var status = Assert.IsType<KodoStatusPane>(registry.Create(Descriptor(PaneKinds.KodoStatus)));
        var fleet = Assert.IsType<KodoFleetPane>(registry.Create(Descriptor(PaneKinds.KodoFleet)));

        Assert.NotNull(status.Model);
        Assert.Null(status.UnavailableText);
        Assert.NotNull(fleet.Model);
    }

    [Fact]
    public void Each_pane_kind_is_registered_by_exactly_one_module()
    {
        var kinds = KodoPanes.Modules.Select(m => m.Id).ToList();

        Assert.Equal(kinds.Distinct(StringComparer.Ordinal).Count(), kinds.Count);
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

    [Fact]
    public void The_modules_contribute_every_proposed_mnemonic_command()
    {
        var registered = new List<string>();
        foreach (var module in KodoPanes.Modules.OfType<Bazaar.Contracts.Modules.IClientModule>())
        {
            var builder = new Bazaar.Contracts.Modules.ClientModuleBuilder(module.Manifest);
            module.Register(builder);
            registered.AddRange(builder.RegisteredCommands);
        }

        Assert.Equal(KodoMnemonics.Proposed.Select(m => m.CommandId).Order(), registered.Order());
    }
}
