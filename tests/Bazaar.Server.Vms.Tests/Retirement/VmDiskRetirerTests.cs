using Bazaar.Contracts.Soul;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Retirement;
using Bazaar.Server.Vms.Tests.Lifecycle;

namespace Bazaar.Server.Vms.Tests.Retirement;

/// <summary>The disk retirer against the lifecycle harness: stop and delete steps, idempotency and the parent guards.</summary>
public sealed class VmDiskRetirerTests
{
    private static readonly DateTimeOffset _retainUntil = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Stop_on_a_running_vm_is_done_and_a_second_stop_is_already_done()
    {
        var h = new LifecycleHarness();
        var vm = h.AddVm(VmState.Running);
        var retirer = new VmDiskRetirer(h.Service);
        var disk = ChildDisk(vm);

        var first = await retirer.StopAsync(disk, TestContext.Current.CancellationToken);
        var second = await retirer.StopAsync(disk, TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.Done, first);
        Assert.Equal(RetirementStepStatus.AlreadyDone, second);
        Assert.Equal(VmState.Stopped, h.Store.StateOf(vm.Id));
        Assert.Equal(1, h.Backend.CallCount("Stop"));
    }

    [Fact]
    public async Task Stop_on_an_unknown_vm_is_already_done()
    {
        var h = new LifecycleHarness();
        var retirer = new VmDiskRetirer(h.Service);

        var status = await retirer.StopAsync(ChildDisk(Guid.CreateVersion7()), TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.AlreadyDone, status);
        Assert.Equal(0, h.Backend.CallCount("Stop"));
    }

    [Fact]
    public async Task Delete_child_retires_the_vm_and_a_second_delete_is_already_done()
    {
        var h = new LifecycleHarness();
        var vm = h.AddVm(VmState.Stopped);
        var retirer = new VmDiskRetirer(h.Service);
        var disk = ChildDisk(vm);

        var first = await retirer.DeleteChildDiskAsync(disk, TestContext.Current.CancellationToken);
        var second = await retirer.DeleteChildDiskAsync(disk, TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.Done, first);
        Assert.Equal(RetirementStepStatus.AlreadyDone, second);
        Assert.Equal(VmState.Retired, h.Store.StateOf(vm.Id));
        Assert.Equal(1, h.Backend.CallCount("Retire"));
    }

    [Fact]
    public async Task Delete_child_on_a_running_vm_throws_and_leaves_the_vm_alone()
    {
        var h = new LifecycleHarness();
        var vm = h.AddVm(VmState.Running);
        var retirer = new VmDiskRetirer(h.Service);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await retirer.DeleteChildDiskAsync(ChildDisk(vm), TestContext.Current.CancellationToken));

        Assert.Equal(VmState.Running, h.Store.StateOf(vm.Id));
        Assert.Equal(0, h.Backend.CallCount("Retire"));
    }

    [Fact]
    public async Task Delete_parent_with_other_live_children_throws_before_anything_is_deleted()
    {
        var retirer = new VmDiskRetirer(new LifecycleHarness().Service);
        var parent = new VmParentDisk("image-1", "parent-ref", OtherLiveChildren: 2, ImageRetired: true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await retirer.DeleteParentDiskAsync(parent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Delete_parent_whose_image_is_not_retired_throws()
    {
        var retirer = new VmDiskRetirer(new LifecycleHarness().Service);
        var parent = new VmParentDisk("image-1", "parent-ref", OtherLiveChildren: 0, ImageRetired: false);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await retirer.DeleteParentDiskAsync(parent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Delete_parent_without_a_backend_is_not_supported()
    {
        var retirer = new VmDiskRetirer(new LifecycleHarness().Service);
        var parent = new VmParentDisk(Guid.NewGuid().ToString(), "parent-ref", OtherLiveChildren: 0, ImageRetired: true);

        await Assert.ThrowsAsync<NotSupportedException>(
            async () => await retirer.DeleteParentDiskAsync(parent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Delete_parent_of_a_retired_image_with_no_live_children_asks_the_backend_and_is_done()
    {
        var h = new LifecycleHarness();
        var image = new FakeImages();
        var record = image.Add(GoldenImageState.Retired, backend: "kvm");
        var retirer = new VmDiskRetirer(h.Service, h.Backend, image);

        var status = await retirer.DeleteParentDiskAsync(Parent(record), TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.Done, status);
        var deleted = Assert.Single(h.Backend.DeletedParents);
        Assert.Equal(record.Id, deleted.Parent.Value);
        Assert.Equal("kvm", deleted.Backend);
    }

    [Fact]
    public async Task The_store_not_the_callers_claim_decides_whether_the_image_is_retired()
    {
        var h = new LifecycleHarness();
        var image = new FakeImages();
        var record = image.Add(GoldenImageState.Ready);
        var retirer = new VmDiskRetirer(h.Service, h.Backend, image);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await retirer.DeleteParentDiskAsync(Parent(record), TestContext.Current.CancellationToken));

        Assert.Empty(h.Backend.DeletedParents);
    }

    [Fact]
    public async Task The_store_not_the_callers_claim_decides_whether_a_vm_still_uses_the_image()
    {
        var h = new LifecycleHarness();
        var image = new FakeImages();
        var record = image.Add(GoldenImageState.Retired);
        image.LiveChildren[record.Id] = 1;
        var retirer = new VmDiskRetirer(h.Service, h.Backend, image);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await retirer.DeleteParentDiskAsync(Parent(record), TestContext.Current.CancellationToken));

        Assert.Empty(h.Backend.DeletedParents);
    }

    [Fact]
    public async Task Delete_parent_of_an_unknown_image_is_already_done()
    {
        var h = new LifecycleHarness();
        var retirer = new VmDiskRetirer(h.Service, h.Backend, new FakeImages());
        var parent = new VmParentDisk(Guid.NewGuid().ToString(), "parent-ref", OtherLiveChildren: 0, ImageRetired: true);

        var status = await retirer.DeleteParentDiskAsync(parent, TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.AlreadyDone, status);
        Assert.Empty(h.Backend.DeletedParents);
    }

    private static VmParentDisk Parent(GoldenImageRecord image) => new(image.Id.ToString(), image.Id.ToString(), OtherLiveChildren: 0, ImageRetired: true);

    private sealed class FakeImages : IGoldenImageLookup
    {
        private readonly Dictionary<Guid, GoldenImageRecord> _images = [];

        public Dictionary<Guid, int> LiveChildren { get; } = [];

        public GoldenImageRecord Add(GoldenImageState state, string? backend = null)
        {
            var record = new GoldenImageRecord(Guid.NewGuid(), VmOs.Linux, 1, "sha", "0.1.0", state, DateTimeOffset.UnixEpoch, backend);
            _images[record.Id] = record;
            return record;
        }

        public Task<GoldenImageRecord?> GetNewestReadyGoldenImageAsync(VmOs os, CancellationToken ct = default) =>
            Task.FromResult(_images.Values.FirstOrDefault(i => i.Os == os && i.State == GoldenImageState.Ready));

        public Task<GoldenImageRecord?> GetGoldenImageAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_images.GetValueOrDefault(id));

        public Task<int> CountLiveChildrenAsync(Guid imageId, CancellationToken ct = default) =>
            Task.FromResult(LiveChildren.GetValueOrDefault(imageId));
    }

    private static VmChildDisk ChildDisk(EnvironmentVmRecord vm) =>
        new(vm.Id, vm.BackendRef!, vm.ParentImageId.ToString(), _retainUntil);

    private static VmChildDisk ChildDisk(Guid vmId) =>
        new(vmId, "unknown-ref", Guid.CreateVersion7().ToString(), _retainUntil);
}
