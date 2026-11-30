using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vms.Retirement;

namespace Bazaar.Server.Vms.Tests;

public sealed class NoBackendVmDiskRetirerTests
{
    private static readonly VmChildDisk _child = new(Guid.NewGuid(), "none", "image", DateTimeOffset.UtcNow);

    [Fact]
    public async Task Stopping_a_child_fails_with_a_reason_when_no_backend_exists()
    {
        var retirer = new NoBackendVmDiskRetirer();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => retirer.StopAsync(_child, TestContext.Current.CancellationToken));

        Assert.Contains("No VM backend", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_a_child_disk_never_claims_success_when_no_backend_exists()
    {
        var retirer = new NoBackendVmDiskRetirer();

        await Assert.ThrowsAsync<InvalidOperationException>(() => retirer.DeleteChildDiskAsync(_child, TestContext.Current.CancellationToken));
    }
}
