using System.Collections.Immutable;
using Bazaar.Contracts.Soul;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Souls.Abstractions;
using Cdax.Jobs;

namespace Bazaar.Server.Souls.Tests.Retirement;

/// <summary>The owner confirmation card and the scheduled sweep for held VM disks (doc 07 "Retirement").</summary>
public sealed class VmRetentionSweepTests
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

    private sealed class Days(int days) : IVmRetentionPolicy
    {
        public Task<VmRetention> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new VmRetention(false, TimeSpan.FromDays(days)));
    }

    private sealed class FakeJobs : IJobStore
    {
        public List<(string Kind, string Payload, DateTimeOffset? RunAt, string? Key)> Enqueued { get; } = [];

        public Task<long?> EnqueueAsync(string kind, string payloadJson, DateTimeOffset? runAt = null, string? dedupeKey = null, CancellationToken ct = default)
        {
            if (Enqueued.Any(e => e.Key == dedupeKey))
                return Task.FromResult<long?>(null);
            Enqueued.Add((kind, payloadJson, runAt, dedupeKey));
            return Task.FromResult<long?>(Enqueued.Count);
        }

        public Task<int> FailExhaustedAsync(int maxAttempts, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<JobRecord>> ClaimDueAsync(string owner, TimeSpan lease, int batchSize, IReadOnlyCollection<long> excludeIds, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> ExtendLeaseAsync(long id, string owner, TimeSpan lease, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> CompleteAsync(long id, string owner, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> FailAsync(long id, string owner, int maxAttempts, TimeSpan retryDelay, string errorMessage, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<JobState?> GetAsync(long id, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeApprovals : IOwnerApprovalEnqueuer, IApprovalStore
    {
        private readonly Dictionary<string, Guid> _byKey = [];
        private readonly Dictionary<Guid, ApprovalRequest> _rows = [];

        public Task<Guid> EnqueueAsync(OwnerApprovalEnqueueRequest request, CancellationToken ct = default)
        {
            if (!_byKey.TryGetValue(request.ActionKey, out var id))
            {
                id = Guid.NewGuid();
                _byKey[request.ActionKey] = id;
                _rows[id] = new ApprovalRequest(id, request.AgentId, Guid.Empty, request.Tool, null, [], "{}", ImmutableArray<TaintSource>.Empty,
                    ApprovalStatus.Pending, _now, _now.AddDays(1));
            }

            return Task.FromResult(id);
        }

        public int Cards => _rows.Count;

        public ApprovalRequest Only() => _rows.Values.Single();

        public void Set(ApprovalStatus status)
        {
            var row = _rows.Values.OrderByDescending(r => r.RequestedAt).Last();
            _rows[row.Id] = row with { Status = status };
        }

        public Task InsertAsync(ApprovalRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_rows.GetValueOrDefault(id));

        public Task<bool> TryReplaceAsync(Guid id, ApprovalStatus expected, ApprovalRequest updated, CancellationToken ct = default)
        {
            if (_rows[id].Status != expected)
                return Task.FromResult(false);
            _rows[id] = updated;
            return Task.FromResult(true);
        }
    }

    private sealed class Rig
    {
        public Rig(IVmRetentionPolicy retention, bool withApprovals = true)
        {
            Retirement = new RetirementRig(_now);
            Jobs = new FakeJobs();
            Approvals = withApprovals ? new FakeApprovals() : null;
            FollowUp = new VmRetentionFollowUp(Jobs, Retirement.Clock, TimeSpan.FromHours(1));
            var factory = new RetirementRequestFactory(new TwoVms(), retention, Retirement.Clock);
            Observer = new SoulRetirementObserver(new Bindings(), Retirement.Coordinator, factory, FollowUp, Retirement.Clock);
            Handler = new VmRetentionSweepJobHandler(Observer, FollowUp, Retirement.Clock, Approvals, Approvals);
        }

        public RetirementRig Retirement { get; }

        public FakeJobs Jobs { get; }

        public FakeApprovals? Approvals { get; }

        public VmRetentionFollowUp FollowUp { get; }

        public SoulRetirementObserver Observer { get; }

        public VmRetentionSweepJobHandler Handler { get; }

        public Task RunLastJobAsync()
        {
            var (_, payload, _, key) = Jobs.Enqueued[^1];
            return Handler.HandleAsync(new JobRecord(Jobs.Enqueued.Count, VmRetentionFollowUp.JobKind, key, 1, payload), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Retirement_with_held_disks_queues_one_sweep_job()
    {
        var rig = new Rig(new DefaultVmRetentionPolicy());

        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        var job = Assert.Single(rig.Jobs.Enqueued);
        Assert.Equal(VmRetentionFollowUp.JobKind, job.Kind);
        Assert.Equal(_now.AddHours(1), job.RunAt);
    }

    [Fact]
    public async Task Retirement_with_nothing_held_queues_no_job()
    {
        var rig = new Rig(new DefaultVmRetentionPolicy());
        var subject = new SoulRetirementSubject(_soulId, _agentId);
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);
        await rig.Observer.ConfirmVmDeletionAsync(subject, TestContext.Current.CancellationToken);
        var queued = rig.Jobs.Enqueued.Count;

        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        // The second retirement finds the child disks gone and the parents refused (images not retired): nothing left to hold.
        Assert.Equal(queued, rig.Jobs.Enqueued.Count);
    }

    [Fact]
    public async Task The_sweep_asks_the_owner_once_and_keeps_the_disks_while_the_card_is_pending()
    {
        var rig = new Rig(new DefaultVmRetentionPolicy());
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        await rig.RunLastJobAsync();
        rig.Retirement.Clock.Now = _now.AddHours(1);
        await rig.RunLastJobAsync();

        Assert.Equal(1, rig.Approvals!.Cards);
        Assert.Equal(VmRetentionSweepJobHandler.ApprovalTool, rig.Approvals.Only().Tool);
        Assert.Equal(0, rig.Retirement.Disks.ChildDelete.Calls);
        Assert.True(rig.Jobs.Enqueued.Count >= 2, "A still-held agent queues its next sweep.");
    }

    [Fact]
    public async Task An_approved_card_deletes_the_disks_consumes_the_card_and_ends_the_chain()
    {
        var rig = new Rig(new DefaultVmRetentionPolicy());
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);
        await rig.RunLastJobAsync();
        rig.Approvals!.Set(ApprovalStatus.Approved);
        var queued = rig.Jobs.Enqueued.Count;

        await rig.RunLastJobAsync();

        Assert.Equal(2, rig.Retirement.Disks.ChildDelete.Calls);
        Assert.Equal(ApprovalStatus.Consumed, rig.Approvals.Only().Status);
        Assert.Equal(queued, rig.Jobs.Enqueued.Count);
    }

    [Fact]
    public async Task A_denied_card_keeps_the_disks_and_ends_the_chain()
    {
        var rig = new Rig(new Days(1));
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);
        await rig.RunLastJobAsync();
        rig.Approvals!.Set(ApprovalStatus.Denied);
        rig.Retirement.Clock.Now = _now.AddDays(5);
        var queued = rig.Jobs.Enqueued.Count;

        await rig.RunLastJobAsync();

        Assert.Equal(0, rig.Retirement.Disks.ChildDelete.Calls);
        Assert.Equal(queued, rig.Jobs.Enqueued.Count);
    }

    [Fact]
    public async Task An_expired_card_is_replaced_by_a_new_one_in_the_next_round()
    {
        var rig = new Rig(new DefaultVmRetentionPolicy());
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);
        await rig.RunLastJobAsync();
        rig.Approvals!.Set(ApprovalStatus.Expired);
        rig.Retirement.Clock.Now = _now.AddHours(2);
        await rig.RunLastJobAsync();
        rig.Retirement.Clock.Now = _now.AddHours(3);

        await rig.RunLastJobAsync();

        Assert.Equal(2, rig.Approvals.Cards);
        Assert.Equal(0, rig.Retirement.Disks.ChildDelete.Calls);
    }

    [Fact]
    public async Task A_day_window_releases_the_disks_without_the_owner_once_it_has_passed()
    {
        var rig = new Rig(new Days(2));
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        rig.Retirement.Clock.Now = _now.AddDays(1);
        await rig.RunLastJobAsync();
        Assert.Equal(0, rig.Retirement.Disks.ChildDelete.Calls);

        rig.Retirement.Clock.Now = _now.AddDays(2).AddMinutes(1);
        await rig.RunLastJobAsync();
        Assert.Equal(2, rig.Retirement.Disks.ChildDelete.Calls);
    }

    [Fact]
    public async Task Without_the_approval_modules_the_sweep_still_releases_day_window_disks()
    {
        var rig = new Rig(new Days(1), withApprovals: false);
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        rig.Retirement.Clock.Now = _now.AddDays(1).AddMinutes(1);
        await rig.RunLastJobAsync();

        Assert.Equal(2, rig.Retirement.Disks.ChildDelete.Calls);
    }

    [Fact]
    public async Task Without_a_job_store_nothing_is_queued()
    {
        var clock = new ManualClock(_now);
        var followUp = new VmRetentionFollowUp(null, clock);
        var report = new RetirementReport(_soulId, _agentId, [new RetirementStepResult(RetirementStepKind.VmChildDiskDelete, RetirementStepStatus.Deferred, "held")]);

        Assert.False(await followUp.ScheduleAsync(report, _now, TestContext.Current.CancellationToken));
    }
}
