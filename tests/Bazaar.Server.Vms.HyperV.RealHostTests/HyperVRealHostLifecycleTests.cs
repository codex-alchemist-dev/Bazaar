using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.HyperV.RealHostTests;

/// <summary>
/// The backend against the real Hyper-V host with a blank parent disk (no OS, so no guest): proves the PowerShell script, the differencing disk,
/// the VM hardening and the state machine on a real host. Boot and guest channel are in <see cref="HyperVGoldenImageTests"/>.
/// </summary>
public sealed class HyperVRealHostLifecycleTests
{
    [RealHostFact]
    public async Task Create_start_checkpoint_restore_stop_and_retire_on_the_real_host()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scratch = new RealHostScratch();
        var (image, _) = await RealHostScratch.CreateBlankParentAsync(scratch.Images);
        var backend = scratch.Backend(new DirectoryParentResolver(scratch.Images));

        var vm = scratch.Track(await backend.CreateChildAsync(image, new VmSpec(VmOs.Linux, 1, 512, 1), ct));
        Assert.True(HyperVNames.IsVmName(vm.BackendRef));
        Assert.Equal(VmState.Stopped, await backend.GetStateAsync(vm, ct));
        Assert.NotNull(await scratch.Host.GetVmIdAsync(vm.BackendRef, ct));
        Assert.True(File.Exists(Path.Combine(scratch.Vms, vm.BackendRef, "disk.vhdx")));

        var hardening = await RealHostScratch.RunPowerShellAsync(
            $"$v = Get-VM -Name '{vm.BackendRef}'; " +
            "$a = @(Get-VMNetworkAdapter -VM $v | Where-Object { $_.SwitchName }).Count; " +
            "\"gen=$($v.Generation) dyn=$((Get-VMMemory -VM $v).DynamicMemoryEnabled) auto=$($v.AutomaticCheckpointsEnabled) dvd=$(@(Get-VMDvdDrive -VM $v).Count) connected=$a nested=$((Get-VMProcessor -VM $v).ExposeVirtualizationExtensions)\"");
        Assert.Contains("gen=2", hardening, StringComparison.Ordinal);
        Assert.Contains("dyn=False", hardening, StringComparison.Ordinal);
        Assert.Contains("auto=False", hardening, StringComparison.Ordinal);
        Assert.Contains("dvd=0", hardening, StringComparison.Ordinal);
        Assert.Contains("connected=0", hardening, StringComparison.Ordinal);
        Assert.Contains("nested=False", hardening, StringComparison.Ordinal);

        await backend.StartAsync(vm, ct);
        Assert.Equal(VmState.Running, await backend.GetStateAsync(vm, ct));
        await backend.StopAsync(vm, StopMode.Force, ct);
        Assert.Equal(VmState.Stopped, await backend.GetStateAsync(vm, ct));

        // The backend takes and restores checkpoints only while the VM is off or saved (doc 16).
        var checkpoint = await backend.CheckpointAsync(vm, ct);
        await backend.RestoreAsync(vm, checkpoint, ct);
        await backend.StartAsync(vm, ct);
        Assert.Equal(VmState.Running, await backend.GetStateAsync(vm, ct));
        await backend.StopAsync(vm, StopMode.Force, ct);

        await backend.RetireAsync(vm, ct);
        Assert.Equal(HyperVVmState.Missing, await scratch.Host.GetStateAsync(vm.BackendRef, ct));
        var folder = Path.Combine(scratch.Vms, vm.BackendRef);
        var left = Directory.Exists(folder) ? string.Join(", ", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(folder, p))) : string.Empty;
        Assert.True(left.Length == 0, "Left behind after retire: " + left);
    }

    [RealHostFact]
    public async Task Save_state_and_start_again_on_the_real_host()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scratch = new RealHostScratch();
        var (image, _) = await RealHostScratch.CreateBlankParentAsync(scratch.Images);
        var backend = scratch.Backend(new DirectoryParentResolver(scratch.Images));

        var vm = scratch.Track(await backend.CreateChildAsync(image, new VmSpec(VmOs.Windows, 1, 512, 1), ct));
        await backend.StartAsync(vm, ct);
        await backend.SaveStateAsync(vm, ct);
        Assert.Equal(HyperVVmState.Saved, await scratch.Host.GetStateAsync(vm.BackendRef, ct));
        await backend.StartAsync(vm, ct);
        Assert.Equal(VmState.Running, await backend.GetStateAsync(vm, ct));
        await backend.StopAsync(vm, StopMode.Force, ct);
        await backend.RetireAsync(vm, ct);
    }

    [RealHostFact]
    public async Task Removing_a_missing_vm_succeeds_and_a_parent_disk_is_deleted_only_by_its_own_name()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scratch = new RealHostScratch();
        var (_, parent) = await RealHostScratch.CreateBlankParentAsync(scratch.Images);

        await scratch.Host.RemoveAsync(HyperVNames.Vm(Guid.NewGuid()), deleteDisk: true, ct);

        await scratch.Host.DeleteParentDiskAsync(parent, ct);
        Assert.False(File.Exists(parent));
        await scratch.Host.DeleteParentDiskAsync(parent, ct);
    }
}
