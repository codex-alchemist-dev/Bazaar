using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Kodo.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Kodo.Tests.Panes;

public class KodoPaneModuleTests
{
    private static PaneDescriptor Descriptor(string kind) =>
        new(kind, "test", string.Empty, JsonElement.Parse("{}"));

    [Fact]
    public void The_module_registers_the_status_and_fleet_panes_under_their_kinds()
    {
        var registry = PaneRegistry.Compose(KodoPanes.Modules);

        Assert.True(registry.Contains(PaneKinds.KodoStatus));
        Assert.True(registry.Contains(PaneKinds.KodoFleet));
        Assert.Equal([PaneKinds.KodoStatus, PaneKinds.KodoFleet], KodoPanes.Modules.Select(m => m.Id));
    }

    [Fact]
    public void The_default_permissions_allow_viewing_and_no_control()
    {
        var permissions = new KodoViewOnlyPermissions();

        Assert.True(permissions.Can(KodoPermissions.ViewStatus));
        Assert.True(permissions.Can(KodoPermissions.ViewFleet));
        Assert.False(permissions.Can(KodoPermissions.ControlRestart));
        Assert.False(permissions.Can(KodoPermissions.ControlRollback));
        Assert.False(permissions.Can(KodoPermissions.IncidentExit));
    }

    [AvaloniaFact]
    public void A_status_pane_with_no_stream_says_unobserved_and_never_healthy()
    {
        var registry = PaneRegistry.Compose(KodoPanes.ModulesFor(new KodoLiveSource(new KodoStreamSession(TimeProvider.System), new KodoViewOnlyPermissions(), TimeProvider.System)));
        var pane = registry.Create(Descriptor(PaneKinds.KodoStatus));

        Assert.True(registry.TryBuildView(pane, out var built));
        var view = Assert.IsType<KodoStatusView>(built);
        var window = new Window { Content = view };
        window.Show();

        var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
        Assert.Contains(texts, t => t.Contains("nobserved", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("Healthy", texts);
        Assert.Empty(view.GetLogicalDescendants().OfType<Button>());
    }

    [AvaloniaFact]
    public void A_fleet_pane_builds_a_view_with_no_devices()
    {
        var registry = PaneRegistry.Compose(KodoPanes.ModulesFor(new KodoLiveSource(new KodoStreamSession(TimeProvider.System), new KodoViewOnlyPermissions(), TimeProvider.System)));
        var pane = registry.Create(Descriptor(PaneKinds.KodoFleet));

        Assert.True(registry.TryBuildView(pane, out var built));
        Assert.IsType<KodoFleetView>(built);
    }
}
