using System.Reflection;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Bazaar.Server.Vms.Abstractions;
using AgentVmInfo = Bazaar.Server.Vms.Abstractions.AgentVmInfo;

namespace Bazaar.Server.VmEnvironment.Tests;

internal sealed class FakeDirectory(List<AgentVmInfo> vms) : IAgentVmDirectory
{
    public Task<IReadOnlyList<AgentVmInfo>> ListForAgentAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AgentVmInfo>>(vms.Where(v => v.AgentId == agentId).ToList());

    public Task<IReadOnlyList<AgentVmInfo>> ListRunningAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AgentVmInfo>>(vms.Where(v => v.State == VmRunState.Running).ToList());
}

internal sealed class FakeStarter(List<AgentVmInfo> vms) : IVmStarter
{
    public List<Guid> Started { get; } = [];

    public VmControlOutcome Outcome { get; set; } = VmControlOutcome.Applied;

    public bool Throw { get; set; }

    public Task<VmControlResult> StartAsync(Guid vmId, CancellationToken ct)
    {
        if (Throw)
            throw new InvalidOperationException("backend down");
        if (Outcome == VmControlOutcome.Applied)
        {
            Started.Add(vmId);
            var i = vms.FindIndex(v => v.VmId == vmId);
            vms[i] = vms[i] with { State = VmRunState.Running };
        }

        return Task.FromResult(new VmControlResult(Outcome, VmRunState.Running));
    }
}

internal sealed class FakeChannels : IGuestChannelDirectory
{
    public HashSet<Guid> Connected { get; } = [];

    private static readonly IGuestChannel _channel = DispatchProxy.Create<IGuestChannel, NullProxy>();

    public ValueTask<IGuestChannel?> TryGetByVmAsync(Guid vmId, CancellationToken ct) =>
        ValueTask.FromResult(Connected.Contains(vmId) ? _channel : null);

    public ValueTask<AgentGuest?> TryGetAsync(string agentId, VmMounts.Abstractions.GuestOs os, CancellationToken ct) => ValueTask.FromResult<AgentGuest?>(null);

    public ValueTask<IReadOnlyList<AgentGuest>> ListAsync(string agentId, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AgentGuest>>([]);

#pragma warning disable CA1852 // DispatchProxy needs a non-sealed type.
    private class NullProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }
#pragma warning restore CA1852
}

internal sealed class FakeMountStore : IScopedMountStore
{
    public List<ScopedMountRow> Rows { get; } = [];

    public Task<MountInsertResult> TryInsertAsync(ScopedMountRow row, VmMounts.Abstractions.GuestOs guestOs, CancellationToken ct) => throw new NotSupportedException();

    public Task<VmMounts.Abstractions.GuestOs?> GetVmGuestOsAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<ScopedMountRow>> ListAttachedAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ScopedMountRow>>(Rows);

    public Task<ScopedMountRow?> GetAsync(Guid mountId, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<ScopedMountRow>> ListAttachedForAgentAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ScopedMountRow>>(Rows.Where(r => r.AgentId == agentId).ToList());

    public Task<bool> MarkDetachedAsync(Guid mountId, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeMounts(FakeMountStore store) : IMountManager
{
    public List<MountSpec> Attached { get; } = [];

    public MountRefusalReason? Refuse { get; set; }

    public Task<AttachedMount> AttachAsync(MountSpec spec, CancellationToken ct)
    {
        if (Refuse is { } reason)
            throw new MountRefusedException(reason, "no");
        Attached.Add(spec);
        var id = Guid.NewGuid();
        store.Rows.Add(new ScopedMountRow(id, spec.AgentId, spec.VmId, spec.Kind, spec.HostPath, spec.GuestPath, spec.Mode, null));
        return Task.FromResult(new AttachedMount(id, spec.AgentId, spec.VmId, spec.Kind, spec.Mode, spec.HostPath, spec.GuestPath, 0, 0));
    }

    public Task<DetachResult> DetachAsync(Guid mountId, DetachReason reason, CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<DetachResult>> DetachAllForAgentAsync(Guid agentId, DetachReason reason, CancellationToken ct) => throw new NotSupportedException();

    public Task<WriteBackResult> WriteBackProfileAsync(Guid mountId, CancellationToken ct) => throw new NotSupportedException();

    public Task<bool> ReportCanaryTokenUseAsync(string tokenValue, string source, CancellationToken ct) => throw new NotSupportedException();

    public Task<int> RearmWatchesAsync(CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeShares(string root) : IWorkShareLayout
{
    public string WorkShareRoot(Guid agentId) => Path.Combine(root, agentId.ToString("N"), "work");

    public string PassportFolder(Guid agentId) => Path.Combine(root, agentId.ToString("N"), "soul");
}

internal sealed class FakeLayouts : IGuestMountLayoutProvider
{
    public GuestMountLayout GetLayout(VmMounts.Abstractions.GuestOs os) =>
        os == VmMounts.Abstractions.GuestOs.Windows ? GuestMountLayout.DefaultWindows : GuestMountLayout.DefaultLinux;
}
