using Bazaar.ModuleRebuild;
using Bazaar.Server.Identity.Signing;
using Bazaar.Server.Security;
using Bazaar.Server.Security.Approvals;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Identity.Signing.Tests;

public sealed class OwnerRebuildSigningApprovalTests
{
    private sealed class Store(FakeTimeProvider time) : IOwnerApprovalEnqueuer, IApprovalStore
    {
        public Dictionary<Guid, ApprovalRequest> Rows { get; } = [];
        public Dictionary<string, Guid> ByKey { get; } = [];

        public Task<Guid> EnqueueAsync(OwnerApprovalEnqueueRequest request, CancellationToken ct = default)
        {
            if (!ByKey.TryGetValue(request.ActionKey, out Guid id))
            {
                id = Guid.NewGuid();
                ByKey[request.ActionKey] = id;
                Rows[id] = new ApprovalRequest(id, request.AgentId, Guid.Empty, request.Tool, null, [], request.Summary, [], ApprovalStatus.Pending, time.GetUtcNow(), time.GetUtcNow().AddHours(24));
            }

            return Task.FromResult(id);
        }

        public Task InsertAsync(ApprovalRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.GetValueOrDefault(id));

        public Task<bool> TryReplaceAsync(Guid id, ApprovalStatus expected, ApprovalRequest updated, CancellationToken ct = default)
        {
            if (Rows[id].Status != expected)
            {
                return Task.FromResult(false);
            }

            Rows[id] = updated;
            return Task.FromResult(true);
        }

        public void Decide(string key, ApprovalStatus status, bool signed = true) =>
            Rows[ByKey[key]] = Rows[ByKey[key]] with
            {
                Status = status,
                DecidedBy = "owner",
                DeviceId = "dev",
                DecidedAt = time.GetUtcNow(),
                Signature = signed ? [1, 2, 3] : null,
            };
    }


    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
    private static readonly RebuildRequest _job = new("b1", 7, ["core", "a"]);

    private (OwnerRebuildSigningApproval Approval, Store Store) Build()
    {
        var store = new Store(_time);
        return (new OwnerRebuildSigningApproval(store, store, _time), store);
    }

    private static string FirstKey(Store store) => store.ByKey.Keys.Single(k => k.EndsWith(".n1", StringComparison.Ordinal));

    [Fact]
    public async Task First_ask_files_one_approval_and_answers_pending_and_asking_again_files_no_second()
    {
        var (approval, store) = Build();

        Assert.Equal(RebuildApproval.Pending, await approval.RequestAsync(_job, Ct));
        Assert.Equal(RebuildApproval.Pending, await approval.RequestAsync(_job, Ct));

        var row = Assert.Single(store.Rows.Values);
        Assert.Equal(OwnerRebuildSigningApproval.Tool, row.Tool);
        Assert.Equal(ApprovalStatus.Pending, row.Status);
    }

    [Fact]
    public async Task A_signed_approval_passes_once_and_the_next_rebuild_of_the_same_set_asks_again()
    {
        var (approval, store) = Build();
        await approval.RequestAsync(_job, Ct);
        store.Decide(FirstKey(store), ApprovalStatus.Approved);

        Assert.Equal(RebuildApproval.Approved, await approval.RequestAsync(_job, Ct));
        Assert.Equal(RebuildApproval.Pending, await approval.RequestAsync(_job, Ct));
        Assert.Equal(2, store.Rows.Count);
    }

    [Fact]
    public async Task A_different_module_set_needs_its_own_approval_whatever_the_order_of_ids()
    {
        var (approval, store) = Build();
        await approval.RequestAsync(_job, Ct);
        await approval.RequestAsync(_job with { SelectedModuleIds = ["a", "core"] }, Ct);
        Assert.Single(store.Rows);

        await approval.RequestAsync(_job with { SelectedModuleIds = ["core"] }, Ct);
        Assert.Equal(2, store.Rows.Count);
    }

    [Theory]
    [InlineData(ApprovalStatus.Denied)]
    [InlineData(ApprovalStatus.Expired)]
    public async Task A_denied_or_expired_ask_is_denied(ApprovalStatus status)
    {
        var (approval, store) = Build();
        await approval.RequestAsync(_job, Ct);
        store.Decide(FirstKey(store), status);

        Assert.Equal(RebuildApproval.Denied, await approval.RequestAsync(_job, Ct));
    }

    [Fact]
    public async Task An_unsigned_approval_is_pending_and_an_enqueue_fault_is_never_an_approval()
    {
        var (approval, store) = Build();
        await approval.RequestAsync(_job, Ct);
        store.Decide(FirstKey(store), ApprovalStatus.Approved, signed: false);
        Assert.Equal(RebuildApproval.Pending, await approval.RequestAsync(_job, Ct));

        var faulty = new OwnerRebuildSigningApproval(new Throwing(), new Store(_time), _time);
        Assert.Equal(RebuildApproval.Pending, await faulty.RequestAsync(_job, Ct));
    }

    private sealed class Throwing : IOwnerApprovalEnqueuer
    {
        public Task<Guid> EnqueueAsync(OwnerApprovalEnqueueRequest request, CancellationToken ct = default) =>
            throw new OwnerApprovalRateLimitedException(request.AgentId);
    }

    [Fact]
    public async Task The_real_enqueuer_accepts_the_tool_name_and_action_key_and_files_the_row()
    {
        var store = new InMemoryApprovalStore();
        var enqueuer = new OwnerApprovalEnqueuer(store, new Bazaar.Server.Security.Policy.InMemoryRateBucketStore(), null, _time);
        var approval = new OwnerRebuildSigningApproval(enqueuer, store, _time);

        Assert.Equal(RebuildApproval.Pending, await approval.RequestAsync(_job, Ct));

        var pending = await store.ListPendingAsync(_time.GetUtcNow(), 10, Ct);
        var row = Assert.Single(pending);
        Assert.Equal(OwnerRebuildSigningApproval.Tool, row.Tool);
    }
}
