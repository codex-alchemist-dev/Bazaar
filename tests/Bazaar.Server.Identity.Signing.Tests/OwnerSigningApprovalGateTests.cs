using Bazaar.Server.Identity.Signing;
using Bazaar.Server.Security.Approvals;
using Cdax.Identity.Signing;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Identity.Signing.Tests;

public sealed class OwnerSigningApprovalGateTests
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

    private const string _key = "identity.signing.rotate.update.v1";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));

    private (OwnerSigningApprovalGate Gate, Store Store) Build()
    {
        var store = new Store(_time);
        return (new OwnerSigningApprovalGate(store, store, _time), store);
    }

    [Fact]
    public async Task First_ask_files_one_approval_and_answers_not_yet_and_asking_again_files_no_second()
    {
        var (gate, store) = Build();

        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));
        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));

        var row = Assert.Single(store.Rows.Values);
        Assert.Equal("identity.signing.rotate", row.Tool);
        Assert.Equal("identity", row.AgentId);
        Assert.Equal(ApprovalStatus.Pending, row.Status);
        Assert.Contains("'update'", row.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_signed_owner_approval_passes_once_and_is_spent()
    {
        var (gate, store) = Build();
        await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct);
        store.Decide(_key, ApprovalStatus.Approved);

        Assert.True(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));
        Assert.Equal(ApprovalStatus.Consumed, store.Rows.Values.Single().Status);
        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));
    }

    [Fact]
    public async Task The_next_key_version_needs_its_own_approval()
    {
        var (gate, store) = Build();
        await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct);
        store.Decide(_key, ApprovalStatus.Approved);
        Assert.True(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));

        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 2, "owner", Ct));
        Assert.Equal(2, store.Rows.Count);
    }

    [Theory]
    [InlineData(ApprovalStatus.Denied)]
    [InlineData(ApprovalStatus.Expired)]
    [InlineData(ApprovalStatus.Pending)]
    [InlineData(ApprovalStatus.Consumed)]
    public async Task Any_status_but_approved_is_not_an_approval(ApprovalStatus status)
    {
        var (gate, store) = Build();
        await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct);
        store.Decide(_key, status);

        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));
    }

    [Fact]
    public async Task An_unsigned_approval_and_an_expired_one_are_refused()
    {
        var (gate, store) = Build();
        await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct);
        store.Decide(_key, ApprovalStatus.Approved, signed: false);
        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));

        store.Decide(_key, ApprovalStatus.Approved);
        _time.Advance(TimeSpan.FromHours(25));
        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));
    }

    [Fact]
    public async Task A_rate_limited_or_refused_enqueue_is_not_an_approval()
    {
        var gate = new OwnerSigningApprovalGate(new Throwing(), new Store(_time), _time);

        Assert.False(await gate.ApproveAsync(SigningOperation.Rotate, "update", 1, "owner", Ct));
    }

    private sealed class Throwing : IOwnerApprovalEnqueuer
    {
        public Task<Guid> EnqueueAsync(OwnerApprovalEnqueueRequest request, CancellationToken ct = default) =>
            throw new OwnerApprovalRateLimitedException(request.AgentId);
    }

    [Fact]
    public async Task The_service_rotates_only_after_the_owner_approves_and_the_retry_succeeds()
    {
        var (gate, store) = Build();
        using var keys = new SigningKeyService([new EcdsaP256Engine()], new AesGcmKeySealer(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()), new InMemorySigningKeyStore(), new Audit(), gate);
        await keys.CreateAsync("update", SigningAlgorithm.EcdsaP256Sha256, "owner", Ct);

        var refused = await Assert.ThrowsAsync<SigningKeyException>(() => keys.RotateAsync("update", "owner", Ct));
        Assert.Equal(SigningFailure.ApprovalDenied, refused.Reason);
        store.Decide(_key, ApprovalStatus.Approved);

        Assert.Equal(2, (await keys.RotateAsync("update", "owner", Ct)).Version);
        var again = await Assert.ThrowsAsync<SigningKeyException>(() => keys.RotateAsync("update", "owner", Ct));
        Assert.Equal(SigningFailure.ApprovalDenied, again.Reason);
    }

    private sealed class Audit : ISigningAuditSink
    {
        public Task WriteAsync(SigningAuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }
}
