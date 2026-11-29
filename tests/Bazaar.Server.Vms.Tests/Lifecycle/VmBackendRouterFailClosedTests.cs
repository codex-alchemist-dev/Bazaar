using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.Tests.Lifecycle;

/// <summary>
/// The router fails closed (doc 16, "VM backend router"): a new VM with no usable backend key is refused, and an existing VM whose stored
/// backend is no longer registered is refused with a clear error. No other backend is ever tried, so nothing is rerouted.
/// </summary>
public sealed class VmBackendRouterFailClosedTests
{
    private static readonly ImageVersionId _parent = new(Guid.CreateVersion7());

    private static VmSpec Spec(string? backend) => new(VmOs.Linux, 2, 2048, 30, backend);

    private static VmBackendRouter Router(RecordingVmBackend hyperV, string? defaultBackend) =>
        new(new Dictionary<string, IVmBackend> { [VmBackendKeys.HyperV] = hyperV }, new VmBackendRouterOptions(defaultBackend));

    [Fact]
    public async Task Creating_with_no_spec_backend_and_no_default_fails_closed_and_calls_nothing()
    {
        var hyperV = new RecordingVmBackend("hyperv");
        var router = Router(hyperV, defaultBackend: null);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => router.CreateChildAsync(_parent, Spec(null), CancellationToken.None));

        Assert.Contains("Bazaar:Vms:DefaultBackend", error.Message, StringComparison.Ordinal);
        Assert.Empty(hyperV.Calls);
    }

    [Fact]
    public async Task Creating_with_a_spec_backend_that_is_not_registered_fails_closed_and_calls_nothing()
    {
        var hyperV = new RecordingVmBackend("hyperv");
        var router = Router(hyperV, defaultBackend: VmBackendKeys.HyperV);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => router.CreateChildAsync(_parent, Spec(VmBackendKeys.Kvm), CancellationToken.None));

        Assert.Contains("'kvm'", error.Message, StringComparison.Ordinal);
        Assert.Empty(hyperV.Calls);
    }

    [Fact]
    public async Task Creating_with_a_default_that_is_not_registered_fails_closed_and_calls_nothing()
    {
        var hyperV = new RecordingVmBackend("hyperv");
        var router = Router(hyperV, defaultBackend: VmBackendKeys.WindowsSandbox);

        await Assert.ThrowsAsync<InvalidOperationException>(() => router.CreateChildAsync(_parent, Spec(null), CancellationToken.None));

        Assert.Empty(hyperV.Calls);
    }

    [Fact]
    public async Task An_existing_vm_whose_stored_backend_is_no_longer_registered_is_refused_and_not_rerouted()
    {
        var hyperV = new RecordingVmBackend("hyperv");
        var router = Router(hyperV, defaultBackend: VmBackendKeys.HyperV);
        var stored = new VmHandle(Guid.NewGuid(), "ref", VmBackendKeys.Kvm);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => router.StartAsync(stored, CancellationToken.None));

        Assert.Contains("'kvm'", error.Message, StringComparison.Ordinal);
        Assert.Contains("does not fall back", error.Message, StringComparison.Ordinal);
        Assert.Empty(hyperV.Calls);
    }

    [Fact]
    public async Task A_vm_with_no_stored_backend_key_is_refused_and_not_rerouted()
    {
        var hyperV = new RecordingVmBackend("hyperv");
        var router = Router(hyperV, defaultBackend: VmBackendKeys.HyperV);

        await Assert.ThrowsAsync<InvalidOperationException>(() => router.StopAsync(new VmHandle(Guid.NewGuid(), "ref"), StopMode.Force, CancellationToken.None));

        Assert.Empty(hyperV.Calls);
    }
}
