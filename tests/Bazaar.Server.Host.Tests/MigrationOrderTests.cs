using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Host.Composition;

namespace Bazaar.Server.Host.Tests;

public sealed class MigrationOrderTests
{
    [Fact]
    public void The_remote_namespace_migrates_before_device_enrolment()
    {
        var order = BazaarMigrationNamespaces.ComponentNamespaces(HostComponents.All.Select(c => c.Manifest)).ToList();

        Assert.True(order.IndexOf("remote") >= 0 && order.IndexOf("remote") < order.IndexOf("device_enrolment"), "device_enrolment needs the remote tables (human, device).");
    }
}
