using Bazaar.Contracts.Soul;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls.Tests.Retirement;

/// <summary>The retirement hook over an agent's two VMs: stopped at once, kept by default, deleted on the owner's confirmation (doc 07, doc 16).</summary>
public sealed class ObserverVmRetirementTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _agentId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _soulId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private sealed class Bindings : ISoulBindings
    {
        public ValueTask<SoulRef?> ResolveAsync(Guid agentId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<SoulRef?>(new SoulRef(_soulId, 1));

        public ValueTask<bool> IsValidStampAsync(Guid agentId, SoulRef soul, CancellationToken cancellationToken) => ValueTask.FromResult(true);
    }

    private sealed class TwoVms : IRetirementVmSource
    {
        public Task<IReadOnlyList<RetirementVm>> ListAsync(Guid agentId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RetirementVm>>(
            [
                new RetirementVm(Guid.NewGuid(), "windows-ref", "windows-image", 3, false),
                new RetirementVm(Guid.NewGuid(), "linux-ref", "linux-image", 3, false),
            ]);
    }

    private static (SoulRetirementObserver Observer, RetirementRig Rig) Build(IVmRetentionPolicy retention)
    {
        var rig = new RetirementRig(_now);
        var factory = new RetirementRequestFactory(new TwoVms(), retention, rig.Clock);
        return (new SoulRetirementObserver(new Bindings(), rig.Coordinator, factory), rig);
    }

    private sealed class Days(int days) : IVmRetentionPolicy
    {
        public Task<VmRetention> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new VmRetention(false, TimeSpan.FromDays(days)));
    }

    [Fact]
    public async Task Retirement_stops_both_vms_and_keeps_their_disks_by_default()
    {
        var (observer, rig) = Build(new DefaultVmRetentionPolicy());

        await observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        Assert.Equal(2, rig.Disks.Stop.Calls);
        Assert.Equal(0, rig.Disks.ChildDelete.Calls);
        Assert.Equal(0, rig.Disks.ParentDelete.Calls);
    }

    [Fact]
    public async Task The_owners_confirmation_deletes_the_held_disks_without_stopping_again()
    {
        var (observer, rig) = Build(new DefaultVmRetentionPolicy());
        await observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        var report = await observer.ConfirmVmDeletionAsync(new SoulRetirementSubject(_soulId, _agentId), TestContext.Current.CancellationToken);

        Assert.Equal(2, rig.Disks.Stop.Calls);
        Assert.Equal(2, rig.Disks.ChildDelete.Calls);
        Assert.Equal(RetirementStepStatus.Done, report.Steps.Single(s => s.Step == RetirementStepKind.VmChildDiskDelete).Status);
        // The images are not retired, so the parents stay and the step is refused rather than done.
        Assert.Equal(0, rig.Disks.ParentDelete.Calls);
    }

    [Fact]
    public async Task A_day_window_holds_the_disks_until_it_has_passed()
    {
        var (observer, rig) = Build(new Days(30));
        await observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);
        Assert.Equal(0, rig.Disks.ChildDelete.Calls);

        rig.Clock.Now = _now.AddDays(29);
        var early = await observer.ReleaseDueVmDisksAsync(new SoulRetirementSubject(_soulId, _agentId), _now, TestContext.Current.CancellationToken);
        Assert.Equal(RetirementStepStatus.Deferred, early.Steps.Single(s => s.Step == RetirementStepKind.VmChildDiskDelete).Status);
        Assert.Equal(0, rig.Disks.ChildDelete.Calls);

        rig.Clock.Now = _now.AddDays(31);
        var report = await observer.ReleaseDueVmDisksAsync(new SoulRetirementSubject(_soulId, _agentId), _now, TestContext.Current.CancellationToken);

        Assert.Equal(2, rig.Disks.ChildDelete.Calls);
        Assert.Equal(RetirementStepStatus.Done, report.Steps.Single(s => s.Step == RetirementStepKind.VmChildDiskDelete).Status);
    }
}
