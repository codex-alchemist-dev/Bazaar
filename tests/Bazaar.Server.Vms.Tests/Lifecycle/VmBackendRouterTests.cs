using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.Tests.Lifecycle;

/// <summary>An <see cref="IVmBackend"/> that records each call under its name and does nothing else. No I/O.</summary>
internal sealed class RecordingVmBackend(string name, bool canSaveState = false) : IVmBackend
{
    private readonly List<string> _calls = [];

    /// <summary>The operations called on this backend, in order.</summary>
    public IReadOnlyList<string> Calls => _calls;

    public bool SupportsSaveState => canSaveState;

    public Task<VmHandle> CreateChildAsync(ImageVersionId parent, VmSpec spec, CancellationToken ct)
    {
        _calls.Add("Create");
        return Task.FromResult(new VmHandle(Guid.CreateVersion7(), $"{name}-child"));
    }

    public Task StartAsync(VmHandle vm, CancellationToken ct)
    {
        _calls.Add("Start");
        return Task.CompletedTask;
    }

    public Task StopAsync(VmHandle vm, StopMode mode, CancellationToken ct)
    {
        _calls.Add("Stop");
        return Task.CompletedTask;
    }

    public Task SaveStateAsync(VmHandle vm, CancellationToken ct)
    {
        _calls.Add("Save");
        return Task.CompletedTask;
    }

    public Task<CheckpointId> CheckpointAsync(VmHandle vm, CancellationToken ct)
    {
        _calls.Add("Checkpoint");
        return Task.FromResult(new CheckpointId(Guid.CreateVersion7()));
    }

    public Task RestoreAsync(VmHandle vm, CheckpointId id, CancellationToken ct)
    {
        _calls.Add("Restore");
        return Task.CompletedTask;
    }

    public Task RetireAsync(VmHandle vm, CancellationToken ct)
    {
        _calls.Add("Retire");
        return Task.CompletedTask;
    }

    public Task<VmState> GetStateAsync(VmHandle vm, CancellationToken ct)
    {
        _calls.Add("GetState");
        return Task.FromResult(VmState.Running);
    }
}

public sealed class VmBackendRouterTests
{
    private static readonly ImageVersionId _parent = new(Guid.CreateVersion7());
    private static readonly VmSpec _spec = new(VmOs.Linux, 2, 2048, 30);
    private static readonly DateTimeOffset _epoch = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Three recording backends under the three backend keys, with the router over them.</summary>
    private sealed record Rig(VmBackendRouter Router, RecordingVmBackend HyperV, RecordingVmBackend Kvm, RecordingVmBackend Sandbox)
    {
        public static Rig Create(string? defaultBackend = null)
        {
            var hyperV = new RecordingVmBackend("hyperv");
            var kvm = new RecordingVmBackend("kvm");
            var sandbox = new RecordingVmBackend("windows-sandbox");
            var backends = new Dictionary<string, IVmBackend>
            {
                [VmBackendKeys.HyperV] = hyperV,
                [VmBackendKeys.Kvm] = kvm,
                [VmBackendKeys.WindowsSandbox] = sandbox,
            };
            return new Rig(new VmBackendRouter(backends, new VmBackendRouterOptions(defaultBackend)), hyperV, kvm, sandbox);
        }

        public RecordingVmBackend ByKey(string key) => key switch
        {
            VmBackendKeys.HyperV => HyperV,
            VmBackendKeys.Kvm => Kvm,
            VmBackendKeys.WindowsSandbox => Sandbox,
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
        };

        public IEnumerable<RecordingVmBackend> All => [HyperV, Kvm, Sandbox];
    }

    private static VmHandle Handle(string? backend) => new(Guid.CreateVersion7(), "ref-1", backend);

    [Theory]
    [InlineData(VmBackendKeys.HyperV)]
    [InlineData(VmBackendKeys.Kvm)]
    [InlineData(VmBackendKeys.WindowsSandbox)]
    public async Task Every_member_goes_to_the_backend_named_by_the_handle(string key)
    {
        var rig = Rig.Create();
        var vm = Handle(key);
        var target = rig.ByKey(key);

        await rig.Router.StartAsync(vm, CancellationToken.None);
        await rig.Router.StopAsync(vm, StopMode.Force, CancellationToken.None);
        await rig.Router.SaveStateAsync(vm, CancellationToken.None);
        await rig.Router.CheckpointAsync(vm, CancellationToken.None);
        await rig.Router.RestoreAsync(vm, new CheckpointId(Guid.CreateVersion7()), CancellationToken.None);
        await rig.Router.RetireAsync(vm, CancellationToken.None);
        Assert.Equal(VmState.Running, await rig.Router.GetStateAsync(vm, CancellationToken.None));

        Assert.Equal(["Start", "Stop", "Save", "Checkpoint", "Restore", "Retire", "GetState"], target.Calls);
        Assert.All(rig.All.Where(b => b != target), b => Assert.Empty(b.Calls));
    }

    [Fact]
    public async Task Create_goes_to_the_backend_named_by_the_spec_and_stamps_the_handle_with_its_key()
    {
        var rig = Rig.Create(defaultBackend: VmBackendKeys.HyperV);

        var handle = await rig.Router.CreateChildAsync(_parent, _spec with { Backend = VmBackendKeys.Kvm }, CancellationToken.None);

        Assert.Equal(VmBackendKeys.Kvm, handle.Backend);
        Assert.Equal(["Create"], rig.Kvm.Calls);
        Assert.Empty(rig.HyperV.Calls);
        Assert.Empty(rig.Sandbox.Calls);
    }

    [Fact]
    public async Task Create_with_a_spec_that_names_no_backend_uses_the_default()
    {
        var rig = Rig.Create(defaultBackend: VmBackendKeys.WindowsSandbox);

        var handle = await rig.Router.CreateChildAsync(_parent, _spec, CancellationToken.None);

        Assert.Equal(VmBackendKeys.WindowsSandbox, handle.Backend);
        Assert.Equal(["Create"], rig.Sandbox.Calls);
        Assert.Empty(rig.HyperV.Calls);
        Assert.Empty(rig.Kvm.Calls);
    }

    [Fact]
    public async Task Create_with_no_spec_backend_and_no_default_fails_closed()
    {
        var rig = Rig.Create();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Router.CreateChildAsync(_parent, _spec, CancellationToken.None));

        Assert.Contains("DefaultBackend", ex.Message, StringComparison.Ordinal);
        Assert.All(rig.All, b => Assert.Empty(b.Calls));
    }

    [Fact]
    public async Task Create_with_an_unregistered_default_fails_closed_and_names_it()
    {
        var rig = Rig.Create(defaultBackend: "vmware");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Router.CreateChildAsync(_parent, _spec, CancellationToken.None));

        Assert.Contains("'vmware'", ex.Message, StringComparison.Ordinal);
        Assert.All(rig.All, b => Assert.Empty(b.Calls));
    }

    [Fact]
    public async Task Create_for_an_unregistered_spec_key_fails_closed_and_never_tries_another_backend()
    {
        var rig = Rig.Create(defaultBackend: VmBackendKeys.HyperV);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.Router.CreateChildAsync(_parent, _spec with { Backend = "hyper-v" }, CancellationToken.None));

        Assert.Contains("'hyper-v'", ex.Message, StringComparison.Ordinal);
        Assert.All(rig.All, b => Assert.Empty(b.Calls));
    }

    [Fact]
    public async Task A_handle_with_an_unregistered_key_fails_closed_and_never_tries_another_backend()
    {
        var rig = Rig.Create();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Router.StartAsync(Handle("vmware"), CancellationToken.None));

        Assert.Contains("'vmware'", ex.Message, StringComparison.Ordinal);
        Assert.All(rig.All, b => Assert.Empty(b.Calls));
    }

    [Fact]
    public async Task A_handle_with_no_key_fails_closed_on_every_member()
    {
        var rig = Rig.Create(defaultBackend: VmBackendKeys.HyperV);
        var vm = Handle(null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Router.GetStateAsync(vm, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Router.StopAsync(vm, StopMode.Graceful, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Router.RetireAsync(vm, CancellationToken.None));

        // A default does not rescue a handle: the handle's own key is the only route for an existing VM.
        Assert.All(rig.All, b => Assert.Empty(b.Calls));
    }

    [Fact]
    public void SupportsSaveState_is_true_only_when_every_registered_backend_can_save()
    {
        var allSave = new VmBackendRouter(
            new Dictionary<string, IVmBackend>
            {
                [VmBackendKeys.HyperV] = new RecordingVmBackend("hyperv", canSaveState: true),
                [VmBackendKeys.Kvm] = new RecordingVmBackend("kvm", canSaveState: true),
            },
            new VmBackendRouterOptions());
        var mixed = new VmBackendRouter(
            new Dictionary<string, IVmBackend>
            {
                [VmBackendKeys.HyperV] = new RecordingVmBackend("hyperv", canSaveState: true),
                [VmBackendKeys.WindowsSandbox] = new RecordingVmBackend("windows-sandbox", canSaveState: false),
            },
            new VmBackendRouterOptions());

        Assert.True(allSave.SupportsSaveState);
        Assert.False(mixed.SupportsSaveState);
    }

    [Fact]
    public void SupportsSaveStateFor_answers_for_the_backend_that_holds_each_vm_in_a_mixed_set()
    {
        var mixed = new VmBackendRouter(
            new Dictionary<string, IVmBackend>
            {
                [VmBackendKeys.HyperV] = new RecordingVmBackend("hyperv", canSaveState: true),
                [VmBackendKeys.WindowsSandbox] = new RecordingVmBackend("windows-sandbox", canSaveState: false),
            },
            new VmBackendRouterOptions());

        Assert.True(mixed.SupportsSaveStateFor(new VmHandle(Guid.NewGuid(), "ref", VmBackendKeys.HyperV)));
        Assert.False(mixed.SupportsSaveStateFor(new VmHandle(Guid.NewGuid(), "ref", VmBackendKeys.WindowsSandbox)));
    }

    [Fact]
    public void SupportsSaveStateFor_fails_closed_on_an_unknown_or_unset_key()
    {
        var router = new VmBackendRouter(
            new Dictionary<string, IVmBackend>
            {
                [VmBackendKeys.HyperV] = new RecordingVmBackend("hyperv", canSaveState: true),
            },
            new VmBackendRouterOptions(DefaultBackend: VmBackendKeys.HyperV));

        Assert.Throws<InvalidOperationException>(() => router.SupportsSaveStateFor(new VmHandle(Guid.NewGuid(), "ref", VmBackendKeys.Kvm)));
        Assert.Throws<InvalidOperationException>(() => router.SupportsSaveStateFor(new VmHandle(Guid.NewGuid(), "ref")));
    }

    [Fact]
    public void A_router_needs_at_least_one_backend()
    {
        Assert.Throws<ArgumentException>(() => new VmBackendRouter(new Dictionary<string, IVmBackend>(), new VmBackendRouterOptions()));
    }

    [Fact]
    public async Task Create_through_the_lifecycle_service_records_the_backend_key_and_later_calls_follow_it()
    {
        var rig = Rig.Create(defaultBackend: VmBackendKeys.HyperV);
        var store = new FakeEnvironmentVmStore();
        var service = new VmLifecycleService(store, rig.Router, new VmOperationLocks(), TimeProvider.System);
        var vm = new EnvironmentVmRecord(
            Guid.CreateVersion7(), Guid.CreateVersion7(), VmOs.Linux, Guid.CreateVersion7(), null, VmState.Absent, 2, 2048, 30, _epoch, _epoch,
            Backend: VmBackendKeys.Kvm);

        await service.CreateAsync(vm, CancellationToken.None);
        await service.StartAsync(vm.Id, CancellationToken.None);

        var row = await store.GetAsync(vm.Id, CancellationToken.None);
        Assert.Equal(VmBackendKeys.Kvm, row!.Backend);
        Assert.Equal("kvm-child", row.BackendRef);
        Assert.Equal(["Create", "Start"], rig.Kvm.Calls);
        Assert.Empty(rig.HyperV.Calls);
    }

    [Fact]
    public async Task A_record_without_a_key_is_created_on_the_default_and_its_key_is_recorded()
    {
        var rig = Rig.Create(defaultBackend: VmBackendKeys.HyperV);
        var store = new FakeEnvironmentVmStore();
        var service = new VmLifecycleService(store, rig.Router, new VmOperationLocks(), TimeProvider.System);
        var vm = new EnvironmentVmRecord(
            Guid.CreateVersion7(), Guid.CreateVersion7(), VmOs.Windows, Guid.CreateVersion7(), null, VmState.Absent, 2, 4096, 60, _epoch, _epoch);

        await service.CreateAsync(vm, CancellationToken.None);

        var row = await store.GetAsync(vm.Id, CancellationToken.None);
        Assert.Equal(VmBackendKeys.HyperV, row!.Backend);
        Assert.Equal(["Create"], rig.HyperV.Calls);
    }
}
