using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Provisioning;
using Bazaar.Server.Vms.Tests.Lifecycle;
using Cdax.Settings;

namespace Bazaar.Server.Vms.Tests.Provisioning;

public class SandboxVmProvisioningServiceTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Images(bool linux = true) : IGoldenImageLookup
    {
        private readonly GoldenImageRecord _linux = new(Guid.NewGuid(), VmOs.Linux, 1, "l", "0.1.0", GoldenImageState.Ready, DateTimeOffset.UnixEpoch);

        public Task<GoldenImageRecord?> GetNewestReadyGoldenImageAsync(VmOs os, CancellationToken ct = default) =>
            Task.FromResult<GoldenImageRecord?>(linux && os == VmOs.Linux ? _linux : null);

        public Task<GoldenImageRecord?> GetGoldenImageAsync(Guid id, CancellationToken ct = default) => Task.FromResult<GoldenImageRecord?>(null);

        public Task<int> CountLiveChildrenAsync(Guid imageId, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class Settings : IVmProvisioningSettings
    {
        public Task<VmSizing> GetSizingAsync(VmOs os, CancellationToken ct) => Task.FromResult(new VmSizing(2, 2048, 30));

        public Task<HeadedVm> GetHeadedVmAsync(CancellationToken ct) => Task.FromResult(HeadedVm.None);
    }

    private sealed class RefusingGuard : IVmStartGuard
    {
        public ValueTask<string?> CheckAsync(VmStartContext vm, CancellationToken ct) => ValueTask.FromResult<string?>("egress not confirmed");
    }

    private sealed class Rig
    {
        public FakeEnvironmentVmStore Store { get; } = new();

        public FakeVmBackend Backend { get; } = new();

        public SandboxVmProvisioningService Sut { get; }

        public Rig(bool guardRefuses = false, bool image = true)
        {
            var lifecycle = new VmLifecycleService(Store, Backend, new VmOperationLocks(), TimeProvider.System, null, guardRefuses ? [new RefusingGuard()] : null);
            Sut = new SandboxVmProvisioningService(Store, new Images(image), lifecycle, new Settings(), TimeProvider.System);
        }
    }

    [Fact]
    public async Task Provisions_a_running_vm_keyed_by_the_sandbox_id_with_no_mounts()
    {
        var rig = new Rig();
        var sandbox = Guid.NewGuid();

        var result = await rig.Sut.ProvisionAsync(new SandboxVmRequest(sandbox, VmGuestOs.Linux), _ct);

        Assert.True(result.Succeeded);
        Assert.Equal(sandbox, result.Vm!.SandboxId);
        var row = Assert.Single(await rig.Store.ListVmsForAgentAsync(sandbox, _ct));
        Assert.Equal(VmState.Running, row.State);
        Assert.Equal(1, rig.Backend.CallCount("Create"));
        Assert.Equal(1, rig.Backend.CallCount("Start"));
        Assert.False(rig.Backend.Specs[0].Headed);
    }

    [Fact]
    public async Task A_second_call_for_the_same_id_returns_the_same_running_vm()
    {
        var rig = new Rig();
        var request = new SandboxVmRequest(Guid.NewGuid(), VmGuestOs.Linux);
        var first = await rig.Sut.ProvisionAsync(request, _ct);

        var again = await rig.Sut.ProvisionAsync(request, _ct);

        Assert.Equal(first.Vm!.VmId, again.Vm!.VmId);
        Assert.Equal(1, rig.Backend.CallCount("Create"));
    }

    [Fact]
    public async Task No_golden_image_fails_and_creates_nothing()
    {
        var rig = new Rig(image: false);

        var result = await rig.Sut.ProvisionAsync(new SandboxVmRequest(Guid.NewGuid(), VmGuestOs.Linux), _ct);

        Assert.Equal(VmProvisionFailureReason.NoGoldenImage, result.Failure!.Reason);
        Assert.Equal(0, rig.Backend.CallCount("Create"));
    }

    [Fact]
    public async Task A_start_guard_refusal_leaves_the_vm_retired_never_running()
    {
        var rig = new Rig(guardRefuses: true);
        var sandbox = Guid.NewGuid();

        var result = await rig.Sut.ProvisionAsync(new SandboxVmRequest(sandbox, VmGuestOs.Linux), _ct);

        Assert.False(result.Succeeded);
        Assert.Equal(VmProvisionFailureReason.Refused, result.Failure!.Reason);
        Assert.Equal(0, rig.Backend.CallCount("Start"));
        var row = Assert.Single(await rig.Store.ListVmsForAgentAsync(sandbox, _ct));
        Assert.Equal(VmState.Retired, row.State);
    }

    [Fact]
    public async Task Retire_stops_then_retires_and_is_idempotent()
    {
        var rig = new Rig();
        var vm = (await rig.Sut.ProvisionAsync(new SandboxVmRequest(Guid.NewGuid(), VmGuestOs.Linux), _ct)).Vm!;

        await rig.Sut.RetireAsync(vm.VmId, _ct);
        await rig.Sut.RetireAsync(vm.VmId, _ct);
        await rig.Sut.RetireAsync(Guid.NewGuid(), _ct);

        Assert.Equal(VmState.Retired, rig.Store.StateOf(vm.VmId));
        Assert.Equal(1, rig.Backend.CallCount("Stop"));
        Assert.Equal(1, rig.Backend.CallCount("Retire"));
    }

    [Fact]
    public async Task No_backend_provisioner_fails_with_a_reason()
    {
        var result = await new NoBackendSandboxProvisioner().ProvisionAsync(new SandboxVmRequest(Guid.NewGuid(), VmGuestOs.Linux), _ct);

        Assert.Equal(VmProvisionFailureReason.NoBackend, result.Failure!.Reason);
    }
}
