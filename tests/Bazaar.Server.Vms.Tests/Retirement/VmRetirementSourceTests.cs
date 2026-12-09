using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Retirement;

namespace Bazaar.Server.Vms.Tests.Retirement;

/// <summary>The agent's VMs as the retirement sees them: both VMs, not the retired one, and other agents' children counted apart.</summary>
public sealed class VmRetirementSourceTests
{
    private static readonly DateTimeOffset _epoch = DateTimeOffset.UnixEpoch;

    [Fact]
    public async Task Lists_both_live_vms_with_their_image_facts_and_leaves_out_the_retired_one()
    {
        var agent = Guid.NewGuid();
        var windowsImage = Guid.NewGuid();
        var linuxImage = Guid.NewGuid();
        var repo = new FakeRepository();
        repo.Images[windowsImage] = Image(windowsImage, VmOs.Windows, GoldenImageState.Retired);
        repo.Images[linuxImage] = Image(linuxImage, VmOs.Linux, GoldenImageState.Ready);
        var windows = Vm(agent, VmOs.Windows, windowsImage, VmState.Stopped);
        var linux = Vm(agent, VmOs.Linux, linuxImage, VmState.Running);
        var oldLinux = Vm(agent, VmOs.Linux, linuxImage, VmState.Retired);
        var otherAgentOnLinux = Vm(Guid.NewGuid(), VmOs.Linux, linuxImage, VmState.Running);
        repo.Vms.AddRange([windows, linux, oldLinux, otherAgentOnLinux]);

        var listed = await new VmRetirementSource(repo).ListAsync(agent, TestContext.Current.CancellationToken);

        Assert.Equal(2, listed.Count);
        var w = listed.Single(v => v.VmId == windows.Id);
        Assert.Equal(windowsImage.ToString(), w.ParentImageId);
        Assert.True(w.ImageRetired);
        Assert.Equal(0, w.OtherLiveChildren);
        var l = listed.Single(v => v.VmId == linux.Id);
        Assert.False(l.ImageRetired);
        Assert.Equal(1, l.OtherLiveChildren);
    }

    [Fact]
    public async Task An_agent_with_no_vms_has_nothing_listed()
    {
        var listed = await new VmRetirementSource(new FakeRepository()).ListAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Empty(listed);
    }

    private static GoldenImageRecord Image(Guid id, VmOs os, GoldenImageState state) => new(id, os, 1, "sha", "0.1.0", state, _epoch);

    private static EnvironmentVmRecord Vm(Guid agent, VmOs os, Guid image, VmState state) =>
        new(Guid.NewGuid(), agent, os, image, "ref-" + Guid.NewGuid().ToString("N"), state, 2, 2048, 30, _epoch, _epoch);

    private sealed class FakeRepository : IEnvironmentRepository
    {
        public Dictionary<Guid, GoldenImageRecord> Images { get; } = [];

        public List<EnvironmentVmRecord> Vms { get; } = [];

        public Task<GoldenImageRecord?> GetGoldenImageAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Images.GetValueOrDefault(id));

        public Task<int> CountLiveChildrenAsync(Guid imageId, CancellationToken ct = default) =>
            Task.FromResult(Vms.Count(v => v.ParentImageId == imageId && v.State != VmState.Retired));

        public Task<IReadOnlyList<EnvironmentVmRecord>> ListVmsForAgentAsync(Guid agentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EnvironmentVmRecord>>(Vms.Where(v => v.AgentId == agentId).ToList());

        public Task<GoldenImageRecord?> GetNewestReadyGoldenImageAsync(VmOs os, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<EnvironmentVmRecord>> ListRunningVmsAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<EnvironmentVmRecord?> GetVmAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();

        public Task InsertVmAsync(EnvironmentVmRecord vm, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<EnvironmentVmRecord>> ListNonRetiredVmsAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> TryUpdateVmStateAsync(Guid vmId, VmState expectedState, VmState newState, DateTimeOffset now, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> SetBackendRefAsync(Guid vmId, string backendRef, string? backend, DateTimeOffset now, string? guestInterface = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> CountGoldenImagesWithoutBackendAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> CountVmsWithoutBackendAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> BackfillGoldenImageBackendAsync(string backend, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> BackfillVmBackendAsync(string backend, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
