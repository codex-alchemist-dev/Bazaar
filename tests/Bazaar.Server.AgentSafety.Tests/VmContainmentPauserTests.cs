using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.AgentSafety.Tests;

public sealed class VmContainmentPauserTests
{
    /// <summary>An in-memory environment store with the compare-and-set the lifecycle service relies on.</summary>
    private sealed class FakeVmStore : IEnvironmentVmStore
    {
        public Dictionary<Guid, EnvironmentVmRecord> Vms { get; } = [];

        public Task<EnvironmentVmRecord?> GetAsync(Guid vmId, CancellationToken ct) =>
            Task.FromResult(Vms.TryGetValue(vmId, out var vm) ? vm : null);

        public Task InsertAsync(EnvironmentVmRecord vm, CancellationToken ct)
        {
            Vms[vm.Id] = vm;
            return Task.CompletedTask;
        }

        public Task<bool> TryUpdateStateAsync(Guid vmId, VmState expected, VmState newState, DateTimeOffset now, CancellationToken ct)
        {
            if (!Vms.TryGetValue(vmId, out var vm) || vm.State != expected)
            {
                return Task.FromResult(false);
            }

            Vms[vmId] = vm with { State = newState, UpdatedAt = now };
            return Task.FromResult(true);
        }

        public Task<bool> SetBackendRefAsync(Guid vmId, string backendRef, string? backend, DateTimeOffset now, string? guestInterface = null, CancellationToken ct = default)
        {
            if (!Vms.TryGetValue(vmId, out var vm))
            {
                return Task.FromResult(false);
            }

            Vms[vmId] = vm with { BackendRef = backendRef, UpdatedAt = now };
            return Task.FromResult(true);
        }
    }

    /// <summary>A backend that records each call, with the save capability set by the test.</summary>
    private sealed class FakeBackend(bool supportsSaveState) : IVmBackend
    {
        public List<string> Calls { get; } = [];
        public bool SupportsSaveState { get; } = supportsSaveState;

        /// <summary>VMs whose save or stop throws.</summary>
        public HashSet<Guid> FailFor { get; } = [];

        /// <summary>What the backend itself reports for a VM; a VM not listed throws, as before.</summary>
        public Dictionary<Guid, VmState> Reported { get; } = [];

        public Task<VmHandle> CreateChildAsync(ImageVersionId parent, VmSpec spec, CancellationToken ct) => throw new NotSupportedException();

        public Task StartAsync(VmHandle vm, CancellationToken ct)
        {
            Calls.Add($"start:{vm.VmId}");
            return Task.CompletedTask;
        }

        public Task StopAsync(VmHandle vm, StopMode mode, CancellationToken ct)
        {
            Calls.Add($"stop-{mode}:{vm.VmId}");
            return FailFor.Contains(vm.VmId) ? throw new InvalidOperationException("stop failed") : Task.CompletedTask;
        }

        public Task SaveStateAsync(VmHandle vm, CancellationToken ct)
        {
            Calls.Add($"save:{vm.VmId}");
            return FailFor.Contains(vm.VmId) ? throw new InvalidOperationException("save failed") : Task.CompletedTask;
        }

        public Task<CheckpointId> CheckpointAsync(VmHandle vm, CancellationToken ct) => throw new NotSupportedException();
        public Task RestoreAsync(VmHandle vm, CheckpointId id, CancellationToken ct) => throw new NotSupportedException();
        public Task RetireAsync(VmHandle vm, CancellationToken ct) => throw new NotSupportedException();
        public Task<VmState> GetStateAsync(VmHandle vm, CancellationToken ct) =>
            Reported.TryGetValue(vm.VmId, out var state) ? Task.FromResult(state) : throw new NotSupportedException();
    }

    private sealed class FakeDirectory(IReadOnlyList<EnvironmentVmRecord> vms) : IAgentVmDirectory
    {
        public Task<IReadOnlyList<EnvironmentVmRecord>> ListAsync(Guid agentId, CancellationToken ct) => Task.FromResult(vms);
    }

    private static EnvironmentVmRecord Vm(Guid agent, VmState state, string? backend = null) =>
        new(Guid.NewGuid(), agent, VmOs.Windows, Guid.NewGuid(), "backend-ref", state, 2, 4096, 60, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, backend);

    private static (VmContainmentPauser Pauser, FakeVmStore Store, FakeBackend Backend) Build(
        bool supportsSaveState, IReadOnlyList<EnvironmentVmRecord> vms)
    {
        var store = new FakeVmStore();
        foreach (var vm in vms)
        {
            store.Vms[vm.Id] = vm;
        }

        var backend = new FakeBackend(supportsSaveState);
        var lifecycle = new VmLifecycleService(store, backend, new VmOperationLocks(), TimeProvider.System);
        return (new VmContainmentPauser(new FakeDirectory(vms), lifecycle, backend), store, backend);
    }

    [Fact]
    public async Task A_backend_that_can_save_saves_the_running_vms_and_leaves_stopped_ones_alone()
    {
        var agent = Guid.NewGuid();
        var running = Vm(agent, VmState.Running);
        var stopped = Vm(agent, VmState.Stopped);
        var (pauser, store, backend) = Build(supportsSaveState: true, [running, stopped]);

        await pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal([$"save:{running.Id}"], backend.Calls);
        Assert.Equal(VmState.Saved, store.Vms[running.Id].State);
        Assert.Equal(VmState.Stopped, store.Vms[stopped.Id].State);
    }

    [Fact]
    public async Task A_backend_that_cannot_save_power_cuts_the_running_vms()
    {
        var agent = Guid.NewGuid();
        var running = Vm(agent, VmState.Running);
        var (pauser, store, backend) = Build(supportsSaveState: false, [running]);

        await pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal([$"stop-Force:{running.Id}"], backend.Calls);
        Assert.Equal(VmState.Stopped, store.Vms[running.Id].State);
    }

    /// <summary>A router over a save-capable Hyper-V fake and a Sandbox fake that cannot save, as a mixed host registers them.</summary>
    private static (VmContainmentPauser Pauser, FakeVmStore Store, FakeBackend HyperV, FakeBackend Sandbox) BuildMixed(
        IReadOnlyList<EnvironmentVmRecord> vms)
    {
        var store = new FakeVmStore();
        foreach (var vm in vms)
        {
            store.Vms[vm.Id] = vm;
        }

        var hyperV = new FakeBackend(supportsSaveState: true);
        var sandbox = new FakeBackend(supportsSaveState: false);
        var router = new VmBackendRouter(
            new Dictionary<string, IVmBackend>
            {
                [VmBackendKeys.HyperV] = hyperV,
                [VmBackendKeys.WindowsSandbox] = sandbox,
            },
            new VmBackendRouterOptions());
        var lifecycle = new VmLifecycleService(store, router, new VmOperationLocks(), TimeProvider.System);
        return (new VmContainmentPauser(new FakeDirectory(vms), lifecycle, router), store, hyperV, sandbox);
    }

    [Fact]
    public async Task In_a_mixed_set_each_vm_is_saved_or_stopped_by_its_own_backend()
    {
        var agent = Guid.NewGuid();
        var hyperVVm = Vm(agent, VmState.Running, VmBackendKeys.HyperV);
        var sandboxVm = Vm(agent, VmState.Running, VmBackendKeys.WindowsSandbox);
        var (pauser, store, hyperV, sandbox) = BuildMixed([hyperVVm, sandboxVm]);

        await pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal([$"save:{hyperVVm.Id}"], hyperV.Calls);
        Assert.Equal([$"stop-Force:{sandboxVm.Id}"], sandbox.Calls);
        Assert.Equal(VmState.Saved, store.Vms[hyperVVm.Id].State);
        Assert.Equal(VmState.Stopped, store.Vms[sandboxVm.Id].State);
    }

    [Fact]
    public async Task In_a_mixed_set_a_vm_with_an_unknown_backend_key_fails_closed_and_the_other_vm_is_still_paused()
    {
        var agent = Guid.NewGuid();
        var unknown = Vm(agent, VmState.Running, "kvm");
        var healthy = Vm(agent, VmState.Running, VmBackendKeys.HyperV);
        var (pauser, store, hyperV, sandbox) = BuildMixed([unknown, healthy]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken));

        // The unrouted VM is neither saved nor stopped by a guess, and no other backend is tried for it.
        Assert.Equal(VmState.Running, store.Vms[unknown.Id].State);
        Assert.Empty(sandbox.Calls);
        Assert.Equal([$"save:{healthy.Id}"], hyperV.Calls);
        Assert.Equal(VmState.Saved, store.Vms[healthy.Id].State);
    }

    [Fact]
    public async Task In_a_mixed_set_a_vm_with_an_unset_backend_key_fails_closed_and_the_other_vm_is_still_paused()
    {
        var agent = Guid.NewGuid();
        var unset = Vm(agent, VmState.Running, backend: null);
        var healthy = Vm(agent, VmState.Running, VmBackendKeys.WindowsSandbox);
        var (pauser, store, hyperV, sandbox) = BuildMixed([unset, healthy]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken));

        Assert.Equal(VmState.Running, store.Vms[unset.Id].State);
        Assert.Empty(hyperV.Calls);
        Assert.Equal([$"stop-Force:{healthy.Id}"], sandbox.Calls);
        Assert.Equal(VmState.Stopped, store.Vms[healthy.Id].State);
    }

    [Fact]
    public async Task A_vm_that_cannot_be_paused_does_not_leave_the_agents_other_vm_running()
    {
        var agent = Guid.NewGuid();
        var broken = Vm(agent, VmState.Running);
        var healthy = Vm(agent, VmState.Running);
        var (pauser, store, backend) = Build(supportsSaveState: true, [broken, healthy]);
        backend.FailFor.Add(broken.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken));

        Assert.Equal(VmState.Running, store.Vms[broken.Id].State);
        Assert.Equal(VmState.Saved, store.Vms[healthy.Id].State);
    }

    [Fact]
    public async Task Every_failed_vm_is_reported_when_more_than_one_fails()
    {
        var agent = Guid.NewGuid();
        var first = Vm(agent, VmState.Running);
        var second = Vm(agent, VmState.Running);
        var (pauser, _, backend) = Build(supportsSaveState: true, [first, second]);
        backend.FailFor.Add(first.Id);
        backend.FailFor.Add(second.Id);

        var error = await Assert.ThrowsAsync<AggregateException>(() => pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken));

        Assert.Equal(2, error.InnerExceptions.Count);
    }

    [Fact]
    public async Task A_restored_vm_that_the_backend_runs_is_power_cut_and_one_that_is_off_is_left_alone()
    {
        var agent = Guid.NewGuid();
        var live = Vm(agent, VmState.Restored);
        var off = Vm(agent, VmState.Restored);
        var (pauser, store, backend) = Build(supportsSaveState: true, [live, off]);
        backend.Reported[live.Id] = VmState.Running;
        backend.Reported[off.Id] = VmState.Stopped;

        await pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal([$"stop-Force:{live.Id}"], backend.Calls);
        Assert.Equal(VmState.Stopped, store.Vms[live.Id].State);
        Assert.Equal(VmState.Restored, store.Vms[off.Id].State);
    }

    [Fact]
    public async Task A_vm_that_stopped_running_before_its_turn_counts_as_paused()
    {
        var agent = Guid.NewGuid();
        var listedRunning = Vm(agent, VmState.Running);
        var (pauser, store, backend) = Build(supportsSaveState: true, [listedRunning]);
        // The directory still lists it as running, but an idle save got there first.
        store.Vms[listedRunning.Id] = listedRunning with { State = VmState.Saved };

        await pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken);

        Assert.Empty(backend.Calls);
    }

    [Fact]
    public async Task Resume_starts_the_saved_and_stopped_vms_and_skips_retired_ones()
    {
        var agent = Guid.NewGuid();
        var saved = Vm(agent, VmState.Saved);
        var stopped = Vm(agent, VmState.Stopped);
        var retired = Vm(agent, VmState.Retired);
        var (pauser, store, backend) = Build(supportsSaveState: true, [saved, stopped, retired]);

        await pauser.ResumeAsync(agent.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal(VmState.Running, store.Vms[saved.Id].State);
        Assert.Equal(VmState.Running, store.Vms[stopped.Id].State);
        Assert.Equal(VmState.Retired, store.Vms[retired.Id].State);
        Assert.Equal(2, backend.Calls.Count(call => call.StartsWith("start:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_non_guid_agent_id_is_refused_because_its_vms_cannot_be_found()
    {
        var (pauser, _, _) = Build(supportsSaveState: false, []);

        await Assert.ThrowsAsync<ArgumentException>(() => pauser.PauseAsync("agent-a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_directory_that_returns_another_agents_vm_does_not_get_it_paused_or_resumed()
    {
        var agent = Guid.NewGuid();
        var own = Vm(agent, VmState.Running);
        var foreign = Vm(Guid.NewGuid(), VmState.Running);
        var foreignSaved = Vm(Guid.NewGuid(), VmState.Saved);
        var (pauser, store, backend) = Build(supportsSaveState: true, [own, foreign, foreignSaved]);

        await pauser.PauseAsync(agent.ToString(), TestContext.Current.CancellationToken);
        await pauser.ResumeAsync(agent.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal(VmState.Running, store.Vms[foreign.Id].State);
        Assert.Equal(VmState.Saved, store.Vms[foreignSaved.Id].State);
        Assert.DoesNotContain(backend.Calls, c => c.EndsWith(foreign.Id.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(backend.Calls, c => c.EndsWith(foreignSaved.Id.ToString(), StringComparison.Ordinal));
    }
}
