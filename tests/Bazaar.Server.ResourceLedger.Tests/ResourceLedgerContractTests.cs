using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.ResourceLedger.Tests;

/// <summary>A ledger under test plus the handles the contract needs: a clock, an audit log, the admin face.</summary>
public sealed record LedgerHarness(IResourceLedger Ledger, IResourceLedgerAdmin Admin, FakeTimeProvider Clock, RecordingAuditLog Audit);

/// <summary>An audit log that keeps what it was given.</summary>
public sealed class RecordingAuditLog : IAuditLog
{
    private readonly Lock _gate = new();
    private readonly List<AuditEntry> _entries = [];

    /// <summary>A copy of the entries so far.</summary>
    public IReadOnlyList<AuditEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    /// <inheritdoc />
    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _entries.Add(e);
        }

        return Task.CompletedTask;
    }
}

/// <summary>A gate with a fixed answer.</summary>
public sealed class FixedGate(bool allow) : IForceReleaseGate
{
    /// <inheritdoc />
    public Task<bool> AllowAsync(Principal actor, Lease lease, CancellationToken ct) => Task.FromResult(allow);
}

/// <summary>A reconciler that answers per holder.</summary>
public sealed class FixedReconciler(Principal owner, ReconcileVerdict verdict) : IResourceReconciler
{
    /// <inheritdoc />
    public bool IsHolder(Principal holder) => holder == owner;

    /// <inheritdoc />
    public Task<ReconcileVerdict> ConfirmAsync(Lease lease, CancellationToken ct) => Task.FromResult(verdict);
}

/// <summary>
/// The behaviour every <see cref="IResourceLedger"/> must show (doc 74 section 6). The in-memory engine runs it today; the durable
/// ledger must pass the same tests by deriving from this class and supplying its own <see cref="Create"/>.
/// </summary>
public abstract class ResourceLedgerContractTests
{
    /// <summary>The pool every test uses.</summary>
    protected static readonly PoolId Vram = new(ResourceKind.VramMb, "gpu:pci:10de:2786");

    /// <summary>Principals.</summary>
    protected static readonly Principal Alice = Principal.Agent("alice");

    /// <summary>A second holder.</summary>
    protected static readonly Principal Bob = Principal.Agent("bob");

    private static readonly Principal _operator = Principal.User("owner");

    /// <summary>
    /// False for a ledger that has no queue yet (it answers a queue request with <see cref="RejectReason.PolicyDenied"/>); the one test
    /// that needs a queue then skips, and says so in the run output instead of passing.
    /// </summary>
    protected virtual bool SupportsQueue => true;

    /// <summary>Creates a ledger with the given policy, force-release gate and lease holders.</summary>
    protected abstract LedgerHarness Create(LedgerPolicy? policy = null, IForceReleaseGate? gate = null, IEnumerable<ILeaseHolder>? holders = null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LeaseRequest Req(Principal holder, long units, string key, LeaseMode mode = LeaseMode.TryNow, TimeSpan? ttl = null, PoolId? pool = null) =>
        new(holder, pool ?? Vram, units, "vm.start", key, mode, ttl);

    private async Task<LedgerHarness> WithPoolAsync(long capacity = 1000, LedgerPolicy? policy = null, IForceReleaseGate? gate = null, IEnumerable<ILeaseHolder>? holders = null)
    {
        var h = Create(policy, gate, holders);
        await h.Admin.ApplyCapacitiesAsync(_operator, [new PoolCapacity(Vram, capacity, 0, 1.0m, "profile:1")], Ct);
        return h;
    }

    private static Lease Granted(LeaseOutcome outcome) => Assert.IsType<LeaseGranted>(outcome).Lease;

    [Fact]
    public async Task A_grant_within_capacity_holds_units_and_a_rejection_beyond_it_is_a_value()
    {
        var h = await WithPoolAsync(1000);

        var first = Granted(await h.Ledger.ReserveAsync(Req(Alice, 600, "a"), Ct));
        var second = await h.Ledger.ReserveAsync(Req(Bob, 500, "b"), Ct);

        Assert.Equal(600, first.Units);
        Assert.Equal(RejectReason.InsufficientCapacity, Assert.IsType<LeaseRejected>(second).Reason);
        Assert.Equal(600, (await h.Ledger.GetPoolAsync(Vram, Ct)).HeldUnits);
    }

    [Fact]
    public async Task An_unknown_pool_is_rejected_not_granted()
    {
        var h = Create();

        var outcome = await h.Ledger.ReserveAsync(Req(Alice, 1, "a", pool: new PoolId(ResourceKind.VramMb, "gpu:none")), Ct);

        Assert.Equal(RejectReason.UnknownPool, Assert.IsType<LeaseRejected>(outcome).Reason);
    }

    [Theory]
    [InlineData(0, "key", "vm.start")]
    [InlineData(-5, "key", "vm.start")]
    [InlineData(1, "", "vm.start")]
    [InlineData(1, "key", "")]
    public async Task An_invalid_request_is_rejected_as_a_value(long units, string key, string purpose)
    {
        var h = await WithPoolAsync();

        var outcome = await h.Ledger.ReserveAsync(new LeaseRequest(Alice, Vram, units, purpose, key), Ct);

        Assert.Equal(RejectReason.InvalidRequest, Assert.IsType<LeaseRejected>(outcome).Reason);
    }

    [Fact]
    public async Task A_retried_reserve_with_the_same_key_returns_the_same_lease_and_holds_once()
    {
        var h = await WithPoolAsync(1000);

        var a = Granted(await h.Ledger.ReserveAsync(Req(Alice, 400, "same"), Ct));
        var b = Granted(await h.Ledger.ReserveAsync(Req(Alice, 400, "same"), Ct));

        Assert.Equal(a.LeaseId, b.LeaseId);
        Assert.Equal(400, (await h.Ledger.GetPoolAsync(Vram, Ct)).HeldUnits);
    }

    [Fact]
    public async Task Concurrent_holders_never_oversubscribe_a_pool()
    {
        var h = await WithPoolAsync(1000);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 64).Select(i => Task.Run(() => h.Ledger.ReserveAsync(Req(Principal.Agent("a" + i), 100, "k" + i), Ct), Ct)));

        var granted = outcomes.OfType<LeaseGranted>().ToList();
        Assert.Equal(10, granted.Count);
        Assert.Equal(1000, (await h.Ledger.GetPoolAsync(Vram, Ct)).HeldUnits);
        Assert.Equal(granted.Count, granted.Select(g => g.Lease.Fence).Distinct().Count());
    }

    [Fact]
    public async Task Fences_rise_with_every_grant()
    {
        var h = await WithPoolAsync();

        var a = Granted(await h.Ledger.ReserveAsync(Req(Alice, 1, "a"), Ct));
        _ = await h.Ledger.ReleaseAsync(a.LeaseId, "done", Ct);
        var b = Granted(await h.Ledger.ReserveAsync(Req(Alice, 1, "b"), Ct));

        Assert.True(b.Fence > a.Fence);
    }

    [Fact]
    public async Task A_lease_lapses_after_its_ttl_and_a_sweep_frees_its_units()
    {
        var h = await WithPoolAsync();
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 700, "a", ttl: TimeSpan.FromSeconds(30)), Ct));

        h.Clock.Advance(TimeSpan.FromSeconds(31));
        var sweep = await h.Admin.SweepAsync(Ct);

        Assert.Equal(1, sweep.Expired);
        Assert.Equal(LeaseState.Expired, (await h.Ledger.GetAsync(lease.LeaseId, Ct))!.State);
        Assert.Equal(0, (await h.Ledger.GetPoolAsync(Vram, Ct)).HeldUnits);
    }

    [Fact]
    public async Task A_reserve_decides_after_sweeping_so_a_lapsed_lease_does_not_block_it()
    {
        var h = await WithPoolAsync(1000);
        _ = Granted(await h.Ledger.ReserveAsync(Req(Alice, 1000, "a", ttl: TimeSpan.FromSeconds(10)), Ct));

        h.Clock.Advance(TimeSpan.FromSeconds(11));
        var outcome = await h.Ledger.ReserveAsync(Req(Bob, 1000, "b"), Ct);

        Assert.IsType<LeaseGranted>(outcome);
    }

    [Fact]
    public async Task Refresh_extends_a_live_lease()
    {
        var h = await WithPoolAsync();
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 10, "a", ttl: TimeSpan.FromSeconds(30)), Ct));

        h.Clock.Advance(TimeSpan.FromSeconds(20));
        var refreshed = await h.Ledger.RefreshAsync(lease.LeaseId, lease.Fence, Ct);

        Assert.True(refreshed.ExpiresAt > lease.ExpiresAt);
    }

    [Fact]
    public async Task Refreshing_a_lapsed_lease_throws_and_never_revives_it()
    {
        var h = await WithPoolAsync();
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 10, "a", ttl: TimeSpan.FromSeconds(30)), Ct));

        h.Clock.Advance(TimeSpan.FromSeconds(31));

        _ = await Assert.ThrowsAsync<LeaseLapsedException>(() => h.Ledger.RefreshAsync(lease.LeaseId, lease.Fence, Ct));
        _ = await h.Admin.SweepAsync(Ct);
        _ = await Assert.ThrowsAsync<LeaseLapsedException>(() => h.Ledger.RefreshAsync(lease.LeaseId, lease.Fence, Ct));
        Assert.False((await h.Ledger.GetAsync(lease.LeaseId, Ct))!.HoldsCapacity);
    }

    [Fact]
    public async Task Refreshing_with_the_wrong_fence_or_an_unknown_lease_throws()
    {
        var h = await WithPoolAsync();
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 10, "a"), Ct));

        _ = await Assert.ThrowsAsync<LeaseLapsedException>(() => h.Ledger.RefreshAsync(lease.LeaseId, lease.Fence + 5, Ct));
        _ = await Assert.ThrowsAsync<LeaseLapsedException>(() => h.Ledger.RefreshAsync(Guid.NewGuid(), 1, Ct));
    }

    [Fact]
    public async Task Release_is_idempotent_and_a_retry_cannot_fail()
    {
        var h = await WithPoolAsync();
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 10, "a"), Ct));

        var first = await h.Ledger.ReleaseAsync(lease.LeaseId, "done", Ct);
        var second = await h.Ledger.ReleaseAsync(lease.LeaseId, "done again", Ct);

        Assert.Equal(LeaseState.Released, first.State);
        Assert.Equal(LeaseState.Released, second.State);
        Assert.Equal(0, (await h.Ledger.GetPoolAsync(Vram, Ct)).HeldUnits);
    }

    [Fact]
    public async Task Only_the_holder_may_refresh_or_release_with_a_caller_check()
    {
        var h = await WithPoolAsync();
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 10, "a"), Ct));

        _ = await Assert.ThrowsAsync<LeaseHolderMismatchException>(() => h.Ledger.RefreshAsync(Bob, lease.LeaseId, lease.Fence, Ct));
        _ = await Assert.ThrowsAsync<LeaseHolderMismatchException>(() => h.Ledger.ReleaseAsync(Bob, lease.LeaseId, "steal", Ct));
        Assert.Equal(LeaseState.Released, (await h.Ledger.ReleaseAsync(Alice, lease.LeaseId, "mine", Ct)).State);
    }

    [Fact]
    public async Task Force_release_is_denied_without_the_gate_and_works_with_it_and_is_audited_with_the_actor()
    {
        var denied = await WithPoolAsync();
        var lease = Granted(await denied.Ledger.ReserveAsync(Req(Alice, 10, "a"), Ct));
        _ = await Assert.ThrowsAsync<ForceReleaseDeniedException>(() => denied.Admin.ForceReleaseAsync(_operator, lease.LeaseId, "stuck", Ct));
        Assert.True((await denied.Ledger.GetAsync(lease.LeaseId, Ct))!.HoldsCapacity);

        var allowed = await WithPoolAsync(gate: new FixedGate(true));
        var other = Granted(await allowed.Ledger.ReserveAsync(Req(Alice, 10, "a"), Ct));
        var ended = await allowed.Admin.ForceReleaseAsync(_operator, other.LeaseId, "stuck", Ct);

        Assert.Equal(LeaseState.ForceReleased, ended.State);
        var entry = Assert.Single(allowed.Audit.Entries, e => e.Kind == LedgerAuditKinds.LeaseForceReleased);
        Assert.Equal(_operator.ToString(), entry.Actor);
    }

    [Fact]
    public async Task A_queue_request_is_denied_while_the_queue_is_off()
    {
        var h = await WithPoolAsync(100);
        _ = Granted(await h.Ledger.ReserveAsync(Req(Alice, 100, "a"), Ct));

        var outcome = await h.Ledger.ReserveAsync(Req(Bob, 50, "b", LeaseMode.Queue), Ct);

        Assert.Equal(RejectReason.PolicyDenied, Assert.IsType<LeaseRejected>(outcome).Reason);
    }

    [Fact]
    public async Task A_queued_request_is_granted_when_room_appears_and_keeps_its_ticket_as_the_lease_id()
    {
        Assert.SkipUnless(SupportsQueue, "This ledger has no queue table yet (doc 74 section 6.5, migration 0003).");
        var h = await WithPoolAsync(100, new LedgerPolicy { QueueEnabled = true });
        var holder = Granted(await h.Ledger.ReserveAsync(Req(Alice, 100, "a"), Ct));

        var queued = Assert.IsType<LeaseQueued>(await h.Ledger.ReserveAsync(Req(Bob, 60, "b", LeaseMode.Queue), Ct));
        _ = await h.Ledger.ReleaseAsync(holder.LeaseId, "done", Ct);

        var promoted = await h.Ledger.GetAsync(queued.TicketId, Ct);
        Assert.NotNull(promoted);
        Assert.True(promoted.HoldsCapacity);
        Assert.Equal(Bob, promoted.Holder);
    }

    [Fact]
    public async Task A_shrink_never_revokes_a_holder_but_refuses_new_grants()
    {
        var h = await WithPoolAsync(1000);
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 800, "a"), Ct));

        await h.Admin.ApplyCapacitiesAsync(_operator, [new PoolCapacity(Vram, 500, 0, 1.0m, "profile:2")], Ct);

        Assert.True((await h.Ledger.GetAsync(lease.LeaseId, Ct))!.HoldsCapacity);
        Assert.IsType<LeaseRejected>(await h.Ledger.ReserveAsync(Req(Bob, 1, "b"), Ct));
    }

    [Fact]
    public async Task Overcommit_raises_the_limit_above_capacity()
    {
        var h = Create();
        var cpu = new PoolId(ResourceKind.VCpu, "cpu:0");
        await h.Admin.ApplyCapacitiesAsync(_operator, [new PoolCapacity(cpu, 6, 2, 2.0m, "profile:1")], Ct);

        Assert.IsType<LeaseGranted>(await h.Ledger.ReserveAsync(Req(Alice, 12, "a", pool: cpu), Ct));
        Assert.IsType<LeaseRejected>(await h.Ledger.ReserveAsync(Req(Bob, 1, "b", pool: cpu), Ct));
    }

    [Fact]
    public async Task After_a_restart_unconfirmed_leases_still_hold_capacity_and_a_confirmed_one_returns_to_active()
    {
        var h = await WithPoolAsync(1000);
        var kept = Granted(await h.Ledger.ReserveAsync(Req(Alice, 400, "a"), Ct));
        var gone = Granted(await h.Ledger.ReserveAsync(Req(Bob, 300, "b"), Ct));

        await h.Admin.BeginRestartReconcileAsync(Ct);

        Assert.Equal(LeaseState.Unconfirmed, (await h.Ledger.GetAsync(kept.LeaseId, Ct))!.State);
        Assert.Equal(700, (await h.Ledger.GetPoolAsync(Vram, Ct)).HeldUnits);

        var summary = await h.Admin.ReconcileAsync([new FixedReconciler(Alice, ReconcileVerdict.Confirmed), new FixedReconciler(Bob, ReconcileVerdict.Gone)], Ct);

        Assert.Equal(new ReconcileSummary(1, 1, 0), summary);
        Assert.Equal(LeaseState.Active, (await h.Ledger.GetAsync(kept.LeaseId, Ct))!.State);
        Assert.False((await h.Ledger.GetAsync(gone.LeaseId, Ct))!.HoldsCapacity);
        Assert.Equal(400, (await h.Ledger.GetPoolAsync(Vram, Ct)).HeldUnits);
    }

    [Fact]
    public async Task An_unconfirmed_lease_expires_when_the_grace_period_ends()
    {
        var h = await WithPoolAsync(1000, new LedgerPolicy { ReconcileGrace = TimeSpan.FromSeconds(60) });
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 400, "a"), Ct));
        await h.Admin.BeginRestartReconcileAsync(Ct);

        var summary = await h.Admin.ReconcileAsync([], Ct);
        h.Clock.Advance(TimeSpan.FromSeconds(61));
        _ = await h.Admin.SweepAsync(Ct);

        Assert.Equal(1, summary.StillUnknown);
        Assert.False((await h.Ledger.GetAsync(lease.LeaseId, Ct))!.HoldsCapacity);
        Assert.Contains(h.Audit.Entries, e => e.Kind == LedgerAuditKinds.OrphanSuspected || e.Kind == LedgerAuditKinds.LeaseExpired);
    }

    [Fact]
    public async Task A_mass_lapse_above_the_burst_guard_expires_nothing()
    {
        var h = await WithPoolAsync(1000, new LedgerPolicy { MaxExpireBurst = 2 });
        for (var i = 0; i < 5; i++)
        {
            _ = Granted(await h.Ledger.ReserveAsync(Req(Principal.Agent("a" + i), 10, "k" + i, ttl: TimeSpan.FromSeconds(10)), Ct));
        }

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        var sweep = await h.Admin.SweepAsync(Ct);

        Assert.True(sweep.MassExpiryGuarded);
        Assert.Equal(0, sweep.Expired);
        Assert.Equal(5, (await h.Ledger.ListActiveAsync(Ct)).Count);
    }

    [Fact]
    public async Task Capacity_changes_and_expiries_are_audited_as_the_system_actor_and_a_routine_grant_is_not()
    {
        var h = await WithPoolAsync();
        _ = Granted(await h.Ledger.ReserveAsync(Req(Alice, 10, "a", ttl: TimeSpan.FromSeconds(5)), Ct));
        h.Clock.Advance(TimeSpan.FromSeconds(6));
        _ = await h.Admin.SweepAsync(Ct);

        Assert.Equal(_operator.ToString(), Assert.Single(h.Audit.Entries, e => e.Kind == LedgerAuditKinds.PoolCapacityChanged).Actor);
        Assert.Equal("system:resource-ledger", Assert.Single(h.Audit.Entries, e => e.Kind == LedgerAuditKinds.LeaseExpired).Actor);
        Assert.DoesNotContain(h.Audit.Entries, e => e.Kind == LedgerAuditKinds.LeaseGranted);
        Assert.All(h.Audit.Entries, e => JsonDocument.Parse(e.Payload).Dispose());
    }

    [Fact]
    public async Task A_rejection_for_capacity_is_audited_without_failing_the_caller()
    {
        var h = await WithPoolAsync(10);

        _ = await h.Ledger.ReserveAsync(Req(Alice, 20, "a"), Ct);

        Assert.Single(h.Audit.Entries, e => e.Kind == LedgerAuditKinds.LeaseRejected);
    }

    [Fact]
    public async Task A_lease_holder_hears_when_its_lease_is_force_released()
    {
        var holder = new RecordingHolder(Alice);
        var h = await WithPoolAsync(gate: new FixedGate(true), holders: [holder]);
        var lease = Granted(await h.Ledger.ReserveAsync(Req(Alice, 10, "a"), Ct));

        _ = await h.Admin.ForceReleaseAsync(_operator, lease.LeaseId, "stuck", Ct);

        Assert.Equal([lease.LeaseId], holder.Ended);
    }

    private sealed class RecordingHolder(Principal who) : ILeaseHolder
    {
        public List<Guid> Ended { get; } = [];

        public bool IsHolder(Principal holder) => holder == who;

        public Task OnLeaseEndedAsync(Lease lease, CancellationToken ct)
        {
            Ended.Add(lease.LeaseId);
            return Task.CompletedTask;
        }
    }
}

/// <summary>Runs the shared contract against the in-memory engine.</summary>
public sealed class InMemoryResourceLedgerContractTests : ResourceLedgerContractTests
{
    /// <inheritdoc />
    protected override LedgerHarness Create(LedgerPolicy? policy = null, IForceReleaseGate? gate = null, IEnumerable<ILeaseHolder>? holders = null)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        var audit = new RecordingAuditLog();
        var ledger = new InMemoryResourceLedger(clock, new FixedLedgerPolicy(policy), audit, holders, gate);
        return new LedgerHarness(ledger, ledger, clock, audit);
    }
}
