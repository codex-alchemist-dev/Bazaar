using Bazaar.Server.ResourceLedger.Tests;
using Bazaar.Testing.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Bazaar.Server.ResourceLedger.Postgres.Tests;

/// <summary>What only a durable ledger can show: state that survives a restart, the database being down, and the provider's own table.</summary>
public class DurabilityTests
{
    private static readonly PoolId _vram = new(ResourceKind.VramMb, "gpu:pci:10de:2786");
    private static readonly Principal _alice = Principal.Agent("alice");
    private static readonly Principal _bob = Principal.Agent("bob");
    private static readonly Principal _operator = Principal.User("owner");
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LeaseRequest Req(Principal holder, long units, string key, TimeSpan? ttl = null, LeaseMode mode = LeaseMode.TryNow) =>
        new(holder, _vram, units, "vm.start", key, mode, ttl);

    private static PostgresResourceLedger Ledger(PgTestDatabase db, FakeTimeProvider clock, LedgerPolicy? policy = null, RecordingAuditLog? audit = null) =>
        new(db.DataSource, clock, new FixedLedgerPolicy(policy), audit);

    private static async Task<PgTestDatabase> WithPoolAsync(FakeTimeProvider clock, long capacity = 1000)
    {
        var db = await LedgerDatabase.OpenAsync(Ct);
        await Ledger(db, clock).ApplyCapacitiesAsync(_operator, [new PoolCapacity(_vram, capacity, 0, 1.0m, "profile:1")], Ct);
        return db;
    }

    [Fact]
    public async Task Leases_and_fences_survive_a_restart_and_a_new_instance_keeps_counting_them()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var first = Assert.IsType<LeaseGranted>(await Ledger(db, clock).ReserveAsync(Req(_alice, 600, "a"), Ct)).Lease;

        var afterRestart = Ledger(db, clock);
        var seen = await afterRestart.GetAsync(first.LeaseId, Ct);
        var second = await afterRestart.ReserveAsync(Req(_bob, 500, "b"), Ct);

        Assert.Equal(first, seen);
        Assert.Equal(RejectReason.InsufficientCapacity, Assert.IsType<LeaseRejected>(second).Reason);
        Assert.Equal(600, (await afterRestart.GetPoolAsync(_vram, Ct)).HeldUnits);
        var third = Assert.IsType<LeaseGranted>(await afterRestart.ReserveAsync(Req(_bob, 100, "c"), Ct)).Lease;
        Assert.Equal(first.Fence + 1, third.Fence);
    }

    [Fact]
    public async Task A_retry_with_the_same_key_after_a_restart_returns_the_original_lease()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var a = Assert.IsType<LeaseGranted>(await Ledger(db, clock).ReserveAsync(Req(_alice, 400, "same"), Ct)).Lease;

        var b = Assert.IsType<LeaseGranted>(await Ledger(db, clock).ReserveAsync(Req(_alice, 400, "same"), Ct)).Lease;

        Assert.Equal(a, b);
    }

    [Fact]
    public async Task Parallel_retries_of_one_key_make_one_lease_and_hold_the_units_once()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var ledger = Ledger(db, clock);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => ledger.ReserveAsync(Req(_alice, 400, "same"), Ct), Ct)));

        Assert.Single(outcomes.OfType<LeaseGranted>().Select(g => g.Lease.LeaseId).Distinct());
        Assert.Equal(16, outcomes.OfType<LeaseGranted>().Count());
        Assert.Equal(400, (await ledger.GetPoolAsync(_vram, Ct)).HeldUnits);
        Assert.Single(await ledger.ListActiveAsync(Ct));
    }

    [Fact]
    public async Task Two_ledger_instances_over_one_database_never_oversubscribe_together()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock, 1000);
        var one = Ledger(db, clock);
        var two = Ledger(db, clock);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 40).Select(i =>
            Task.Run(() => (i % 2 == 0 ? one : two).ReserveAsync(Req(Principal.Agent("a" + i), 100, "k" + i), Ct), Ct)));

        Assert.Equal(10, outcomes.OfType<LeaseGranted>().Count());
        Assert.Equal(1000, (await one.GetPoolAsync(_vram, Ct)).HeldUnits);
        Assert.Equal(10, outcomes.OfType<LeaseGranted>().Select(g => g.Lease.Fence).Distinct().Count());
    }

    [Fact]
    public async Task A_lease_granted_with_its_own_ttl_is_refreshed_by_that_ttl_not_the_default()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var ledger = Ledger(db, clock);
        var lease = Assert.IsType<LeaseGranted>(await ledger.ReserveAsync(Req(_alice, 10, "a", TimeSpan.FromSeconds(30)), Ct)).Lease;

        clock.Advance(TimeSpan.FromSeconds(10));
        var refreshed = await Ledger(db, clock).RefreshAsync(lease.LeaseId, lease.Fence, Ct);

        Assert.Equal(_t0.AddSeconds(40), refreshed.ExpiresAt);
    }

    [Fact]
    public async Task A_lease_confirmed_after_a_restart_returns_to_active_with_its_own_ttl()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var lease = Assert.IsType<LeaseGranted>(await Ledger(db, clock).ReserveAsync(Req(_alice, 10, "a", TimeSpan.FromSeconds(45)), Ct)).Lease;
        var restarted = Ledger(db, clock);

        await restarted.BeginRestartReconcileAsync(Ct);
        var held = await restarted.GetAsync(lease.LeaseId, Ct);
        var summary = await restarted.ReconcileAsync([new FixedReconciler(_alice, ReconcileVerdict.Confirmed)], Ct);

        Assert.Equal(LeaseState.Unconfirmed, held!.State);
        Assert.Equal(new ReconcileSummary(1, 0, 0), summary);
        var back = await restarted.GetAsync(lease.LeaseId, Ct);
        Assert.Equal(LeaseState.Active, back!.State);
        Assert.Equal(_t0.AddSeconds(45), back.ExpiresAt);
    }

    [Fact]
    public async Task A_late_refresh_commits_the_expiry_before_it_throws()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var ledger = Ledger(db, clock);
        var lease = Assert.IsType<LeaseGranted>(await ledger.ReserveAsync(Req(_alice, 10, "a", TimeSpan.FromSeconds(30)), Ct)).Lease;

        clock.Advance(TimeSpan.FromSeconds(31));
        var thrown = await Assert.ThrowsAsync<LeaseLapsedException>(() => ledger.RefreshAsync(lease.LeaseId, lease.Fence, Ct));

        Assert.Equal("expired", thrown.Reason);
        var stored = await Ledger(db, clock).GetAsync(lease.LeaseId, Ct);
        Assert.Equal(LeaseState.Expired, stored!.State);
        Assert.Equal("ttl", stored.EndReason);
        Assert.Equal(0, (await ledger.GetPoolAsync(_vram, Ct)).HeldUnits);
    }

    [Fact]
    public async Task A_queue_request_is_denied_even_with_the_queue_switched_on_because_there_is_no_queue_table()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock, 100);
        var ledger = Ledger(db, clock, new LedgerPolicy { QueueEnabled = true });
        _ = await ledger.ReserveAsync(Req(_alice, 100, "a"), Ct);

        var outcome = await ledger.ReserveAsync(Req(_bob, 50, "b", mode: LeaseMode.Queue), Ct);

        Assert.Equal(RejectReason.PolicyDenied, Assert.IsType<LeaseRejected>(outcome).Reason);
        Assert.Equal(0, (await ledger.GetPoolAsync(_vram, Ct)).Waiters);
    }

    [Fact]
    public async Task A_queue_request_that_fits_is_granted_like_any_other()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock, 100);

        var outcome = await Ledger(db, clock).ReserveAsync(Req(_alice, 50, "a", mode: LeaseMode.Queue), Ct);

        Assert.IsType<LeaseGranted>(outcome);
    }

    [Fact]
    public async Task Reserve_answers_ledger_unavailable_when_the_database_is_down()
    {
        await using var dead = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1;Pooling=false");
        var ledger = new PostgresResourceLedger(dead, new FakeTimeProvider(_t0));

        var outcome = await ledger.ReserveAsync(Req(_alice, 1, "a"), Ct);

        Assert.Equal(RejectReason.LedgerUnavailable, Assert.IsType<LeaseRejected>(outcome).Reason);
    }

    [Fact]
    public async Task An_invalid_request_is_rejected_without_touching_the_database()
    {
        await using var dead = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=1;Pooling=false");
        var ledger = new PostgresResourceLedger(dead, new FakeTimeProvider(_t0));

        var outcome = await ledger.ReserveAsync(Req(_alice, 0, "a"), Ct);

        Assert.Equal(RejectReason.InvalidRequest, Assert.IsType<LeaseRejected>(outcome).Reason);
    }

    [Fact]
    public async Task A_reused_key_for_a_different_request_or_an_ended_lease_is_refused()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var ledger = Ledger(db, clock);
        var lease = Assert.IsType<LeaseGranted>(await ledger.ReserveAsync(Req(_alice, 10, "k"), Ct)).Lease;

        var otherUnits = await ledger.ReserveAsync(Req(_alice, 20, "k"), Ct);
        var otherHolder = await ledger.ReserveAsync(Req(_bob, 10, "k"), Ct);
        _ = await ledger.ReleaseAsync(lease.LeaseId, "done", Ct);
        var ended = await ledger.ReserveAsync(Req(_alice, 10, "k"), Ct);

        Assert.Equal(RejectReason.InvalidRequest, Assert.IsType<LeaseRejected>(otherUnits).Reason);
        Assert.Equal(RejectReason.InvalidRequest, Assert.IsType<LeaseRejected>(otherHolder).Reason);
        Assert.Equal(RejectReason.InvalidRequest, Assert.IsType<LeaseRejected>(ended).Reason);
    }

    [Fact]
    public async Task Releasing_an_unknown_lease_throws_and_force_releasing_one_throws()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock);
        var ledger = Ledger(db, clock);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => ledger.ReleaseAsync(Guid.NewGuid(), "x", Ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => ledger.ForceReleaseAsync(_operator, Guid.NewGuid(), "x", Ct));
    }

    [Fact]
    public async Task A_pool_the_profile_no_longer_lists_drops_to_zero_and_keeps_its_holders()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock, 1000);
        var ledger = Ledger(db, clock);
        var lease = Assert.IsType<LeaseGranted>(await ledger.ReserveAsync(Req(_alice, 100, "a"), Ct)).Lease;

        await ledger.ApplyCapacitiesAsync(_operator, [new PoolCapacity(new PoolId(ResourceKind.RamMb, "host"), 8000, 0, 1.0m, "profile:2")], Ct);

        var pool = await ledger.GetPoolAsync(_vram, Ct);
        Assert.Equal(0, pool.CapacityUnits);
        Assert.Equal("profile:removed", pool.CapacitySource);
        Assert.True((await ledger.GetAsync(lease.LeaseId, Ct))!.HoldsCapacity);
        Assert.IsType<LeaseRejected>(await ledger.ReserveAsync(Req(_bob, 1, "b"), Ct));
    }

    [Fact]
    public async Task A_shrink_below_the_held_units_raises_an_oversubscribed_finding()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock, 1000);
        var ledger = Ledger(db, clock);
        _ = await ledger.ReserveAsync(Req(_alice, 800, "a"), Ct);

        await ledger.ApplyCapacitiesAsync(_operator, [new PoolCapacity(_vram, 500, 0, 1.0m, "profile:2")], Ct);

        Assert.Contains(ledger.Findings(), f => f.Code == "pool.oversubscribed");
    }

    [Fact]
    public async Task A_mass_lapse_above_the_guard_raises_a_finding_and_an_unconfirmed_expiry_is_flagged_as_a_suspected_orphan()
    {
        var clock = new FakeTimeProvider(_t0);
        await using var db = await WithPoolAsync(clock, 1000);
        var audit = new RecordingAuditLog();
        var ledger = Ledger(db, clock, new LedgerPolicy { MaxExpireBurst = 1, ReconcileGrace = TimeSpan.FromSeconds(10) }, audit);
        _ = await ledger.ReserveAsync(Req(_alice, 10, "a", TimeSpan.FromSeconds(5)), Ct);
        _ = await ledger.ReserveAsync(Req(_bob, 10, "b", TimeSpan.FromSeconds(5)), Ct);
        clock.Advance(TimeSpan.FromMinutes(1));

        var guarded = await ledger.SweepAsync(Ct);

        Assert.True(guarded.MassExpiryGuarded);
        Assert.Contains(ledger.Findings(), f => f.Code == "sweeper.mass_expiry");

        var single = Ledger(db, clock, new LedgerPolicy { MaxExpireBurst = 5, ReconcileGrace = TimeSpan.FromSeconds(10) }, audit);
        await single.BeginRestartReconcileAsync(Ct);
        clock.Advance(TimeSpan.FromSeconds(11));
        var swept = await single.SweepAsync(Ct);

        Assert.Equal(2, swept.Expired);
        Assert.Equal(2, audit.Entries.Count(e => e.Kind == LedgerAuditKinds.OrphanSuspected));
    }
}
