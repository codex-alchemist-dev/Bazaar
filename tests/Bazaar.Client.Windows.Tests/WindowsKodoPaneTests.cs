using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Windows.Tests;

public class WindowsKodoPaneTests
{
    [Fact]
    public void The_windows_head_ships_the_kodo_monitor_panes()
    {
        var registry = PaneRegistry.Compose(WindowsModules.Create());

        Assert.True(registry.Contains(PaneKinds.KodoStatus));
        Assert.True(registry.Contains(PaneKinds.KodoFleet));
    }
}
