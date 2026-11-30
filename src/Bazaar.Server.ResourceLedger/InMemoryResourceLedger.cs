using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.ResourceLedger;

/// <summary>A condition worth a human's attention that is not an audit event: a mass expiry, an oversubscribed pool.</summary>
public sealed record LedgerFinding(string Code, string Subject, string Detail, DateTimeOffset At);

/// <summary>
/// The in-memory ledger: the full lease semantics of doc 74 section 6 in one process, with an injected clock. It is the reference the
/// shared contract tests run against and the fake for modules that lease; the durable Postgres ledger (tables in
/// <c>Sql/components/resource_ledger</c>) must pass the same tests. It is not registered by the component: a ledger that forgets its
/// leases at a restart while the VRAM it described is still in use is the hazard the durable design exists to remove (section 6.3), and
/// a degraded in-memory mode was considered and rejected.
/// </summary>
public sealed class InMemoryResourceLedger(
    TimeProvider? clock = null,
    ILedgerPolicySource? policy = null,
    IAuditLog? audit = null,
    IEnumerable<ILeaseHolder>? holders = null,
    IForceReleaseGate? forceGate = null) : IResourceLedger, IResourceLedgerAdmin
{
    private const int _maxText = 128;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ILedgerPolicySource _policy = policy ?? new FixedLedgerPolicy();
    private readonly LedgerAudit _audit = new(audit, clock ?? TimeProvider.System);
    private readonly IReadOnlyList<ILeaseHolder> _holders = [.. holders ?? []];
    private readonly IForceReleaseGate _forceGate = forceGate ?? new DenyForceReleaseGate();
    private readonly Lock _gate = new();
    private readonly Dictionary<PoolId, PoolRow> _pools = [];
    private readonly Dictionary<Guid, LeaseRow> _leases = [];
    private readonly Dictionary<string, Guid> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<PoolId, List<Waiter>> _waiters = [];
    private readonly List<LedgerFinding> _findings = [];
    private long _arrival;

    /// <summary>The findings so far (mass expiry, oversubscribed pools). The health probes read them.</summary>
    public IReadOnlyList<LedgerFinding> Findings()
    {
        lock (_gate)
        {
            return [.. _findings];
        }
    }

    /// <summary>The unconfirmed leases, so a health probe can see ones that outlive the grace period.</summary>
    public IReadOnlyList<Lease> Unconfirmed()
    {
        lock (_gate)
        {
            return [.. _leases.Values.Where(l => l.Lease.State == LeaseState.Unconfirmed).Select(l => l.Lease)];
        }
    }

    /// <summary>Every pool's state.</summary>
    public IReadOnlyList<PoolState> Pools()
    {
        lock (_gate)
        {
            return [.. _pools.Values.Select(p => StateOf(p)).OrderBy(s => s.Id.ToString(), StringComparer.Ordinal)];
        }
    }

    /// <inheritdoc />
    public async Task<LeaseOutcome> ReserveAsync(LeaseRequest request, CancellationToken ct)
    {
        if (request is null)
        {
            return new LeaseRejected(RejectReason.InvalidRequest, null);
        }

        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        var pending = new List<PendingAudit>();
        var ended = new List<Lease>();
        LeaseOutcome outcome;
        lock (_gate)
        {
            outcome = ReserveCore(request, pol, pending, ended);
        }

        await FlushAsync(pending, ended, ct).ConfigureAwait(false);
        return outcome;
    }

    /// <inheritdoc />
    public Task<Lease> RefreshAsync(Guid leaseId, long fence, CancellationToken ct) => RefreshCoreAsync(null, leaseId, fence, ct);

    /// <inheritdoc />
    public Task<Lease> RefreshAsync(Principal caller, Guid leaseId, long fence, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return RefreshCoreAsync(caller, leaseId, fence, ct);
    }

    /// <inheritdoc />
    public Task<Lease> ReleaseAsync(Guid leaseId, string reason, CancellationToken ct) => ReleaseCoreAsync(null, leaseId, reason, ct);

    /// <inheritdoc />
    public Task<Lease> ReleaseAsync(Principal caller, Guid leaseId, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return ReleaseCoreAsync(caller, leaseId, reason, ct);
    }

    /// <inheritdoc />
    public Task<Lease?> GetAsync(Guid leaseId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult(_leases.TryGetValue(leaseId, out var row) ? row.Lease : null);
        }
    }

    /// <inheritdoc />
    public Task<PoolState> GetPoolAsync(PoolId pool, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pool);
        lock (_gate)
        {
            return Task.FromResult(_pools.TryGetValue(pool, out var row) ? StateOf(row) : new PoolState(pool, 0, 0, 0, 0, 0, "unknown"));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Lease>> ListActiveAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<Lease>>([.. _leases.Values.Select(l => l.Lease).Where(l => l.HoldsCapacity).OrderBy(l => l.GrantedAt).ThenBy(l => l.LeaseId)]);
        }
    }

    /// <inheritdoc />
    public async Task<Lease> ForceReleaseAsync(Principal actor, Guid leaseId, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        Lease current;
        lock (_gate)
        {
            current = _leases.TryGetValue(leaseId, out var row) ? row.Lease : throw new KeyNotFoundException($"Lease {leaseId:D} is unknown.");
        }

        if (!await _forceGate.AllowAsync(actor, current, ct).ConfigureAwait(false))
        {
            throw new ForceReleaseDeniedException(leaseId);
        }

        var pending = new List<PendingAudit>();
        var ended = new List<Lease>();
        Lease result;
        lock (_gate)
        {
            var row = _leases[leaseId];
            if (!row.Lease.HoldsCapacity)
            {
                return row.Lease;
            }

            row.Lease = row.Lease with { State = LeaseState.ForceReleased, EndReason = Clip(reason) };
            result = row.Lease;
            ended.Add(result);
            pending.Add(new PendingAudit(actor, LedgerAuditKinds.LeaseForceReleased, w =>
            {
                w.WriteString("lease_id", result.LeaseId.ToString("D"));
                w.WriteString("holder", result.Holder.ToString());
                w.WriteString("reason", Clip(reason));
            }));
            Promote(result.Pool, _clock.GetUtcNow(), pending);
        }

        await FlushAsync(pending, ended, ct).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc />
    public async Task BeginRestartReconcileAsync(CancellationToken ct)
    {
        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            var until = _clock.GetUtcNow() + pol.ReconcileGrace;
            foreach (var row in _leases.Values.Where(l => l.Lease.State == LeaseState.Active))
            {
                row.Lease = row.Lease with { State = LeaseState.Unconfirmed, ExpiresAt = until };
            }
        }
    }

    /// <inheritdoc />
    public async Task<ReconcileSummary> ReconcileAsync(IReadOnlyList<IResourceReconciler> reconcilers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reconcilers);
        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        List<Lease> unconfirmed;
        lock (_gate)
        {
            unconfirmed = [.. _leases.Values.Where(l => l.Lease.State == LeaseState.Unconfirmed).Select(l => l.Lease)];
        }

        int confirmed = 0, ended = 0, unknown = 0;
        var pending = new List<PendingAudit>();
        var endedLeases = new List<Lease>();
        foreach (var lease in unconfirmed)
        {
            var reconciler = reconcilers.FirstOrDefault(r => r.IsHolder(lease.Holder));
            var verdict = reconciler is null ? ReconcileVerdict.Unknown : await ReconcileOneAsync(reconciler, lease, ct).ConfigureAwait(false);
            lock (_gate)
            {
                var row = _leases[lease.LeaseId];
                if (row.Lease.State != LeaseState.Unconfirmed)
                {
                    continue;
                }

                switch (verdict)
                {
                    case ReconcileVerdict.Confirmed:
                        row.Lease = row.Lease with { State = LeaseState.Active, ExpiresAt = _clock.GetUtcNow() + row.Ttl };
                        confirmed++;
                        break;
                    case ReconcileVerdict.Gone:
                        // The holder knows the claim is gone: it ends now and is not an orphan suspicion.
                        row.Lease = row.Lease with { State = LeaseState.Expired, EndReason = "gone" };
                        endedLeases.Add(row.Lease);
                        pending.Add(ExpiredAudit(row.Lease, "gone"));
                        Promote(row.Lease.Pool, _clock.GetUtcNow(), pending);
                        ended++;
                        break;
                    default:
                        unknown++;
                        break;
                }
            }
        }

        _ = pol;
        await FlushAsync(pending, endedLeases, ct).ConfigureAwait(false);
        return new ReconcileSummary(confirmed, ended, unknown);
    }

    /// <inheritdoc />
    public async Task<SweepResult> SweepAsync(CancellationToken ct)
    {
        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        var pending = new List<PendingAudit>();
        var ended = new List<Lease>();
        SweepResult result;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            DropExpiredWaiters(now);
            var lapsed = _leases.Values.Where(l => l.Lease.HoldsCapacity && l.Lease.ExpiresAt <= now).ToList();
            if (lapsed.Count > pol.MaxExpireBurst)
            {
                AddFinding("sweeper.mass_expiry", "ledger", $"{lapsed.Count} leases lapsed in one pass, above the burst guard of {pol.MaxExpireBurst}; none were expired.", now);
                result = new SweepResult(0, lapsed.Count, true);
            }
            else
            {
                foreach (var row in lapsed)
                {
                    Expire(row, now, pending, ended);
                }

                foreach (var pool in lapsed.Select(l => l.Lease.Pool).Distinct())
                {
                    Promote(pool, now, pending);
                }

                result = new SweepResult(lapsed.Count, lapsed.Count, false);
            }
        }

        await FlushAsync(pending, ended, ct).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc />
    public async Task ApplyCapacitiesAsync(Principal actor, IReadOnlyList<PoolCapacity> capacities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(capacities);
        var pending = new List<PendingAudit>();
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            foreach (var cap in capacities)
            {
                if (cap.CapacityUnits < 0 || cap.Overcommit < 1.0m)
                {
                    continue;
                }

                if (!_pools.TryGetValue(cap.Pool, out var row))
                {
                    row = new PoolRow(cap.Pool);
                    _pools[cap.Pool] = row;
                    Change(actor, row, "none", cap, pending);
                }
                else if (row.Capacity != cap.CapacityUnits || row.Overcommit != cap.Overcommit || row.Source != cap.Source)
                {
                    Change(actor, row, row.Capacity.ToString(CultureInfo.InvariantCulture), cap, pending);
                }

                row.Capacity = cap.CapacityUnits;
                row.Headroom = cap.HeadroomUnits;
                row.Overcommit = cap.Overcommit;
                row.Source = cap.Source;
                if (HeldOf(row.Id) > LimitOf(row))
                {
                    // A shrink never revokes a holder: new grants are refused and a finding says so.
                    AddFinding("pool.oversubscribed", row.Id.ToString(), $"held {HeldOf(row.Id)} units exceeds the limit {LimitOf(row)}.", now);
                }
            }

            // A pool the profile no longer lists (the device is gone) drops to zero. Holders stay; nothing new is granted.
            var listed = capacities.Select(c => c.Pool).ToHashSet();
            foreach (var row in _pools.Values.Where(p => p.Source.StartsWith("profile:", StringComparison.Ordinal) && !listed.Contains(p.Id) && p.Capacity != 0))
            {
                Change(actor, row, row.Capacity.ToString(CultureInfo.InvariantCulture), new PoolCapacity(row.Id, 0, row.Headroom, row.Overcommit, "profile:removed"), pending);
                row.Capacity = 0;
                row.Source = "profile:removed";
            }
        }

        await FlushAsync(pending, [], ct).ConfigureAwait(false);
    }

    private static string Clip(string? text) => string.IsNullOrEmpty(text) ? "unspecified" : text.Length > _maxText ? text[.._maxText] : text;

    private static bool Valid(LeaseRequest r) =>
        r.Holder is not null && r.Pool is not null && Enum.IsDefined(r.Pool.Kind)
        && !string.IsNullOrWhiteSpace(r.Pool.DeviceKey) && r.Pool.DeviceKey.Length <= 256
        && r.Units > 0
        && !string.IsNullOrWhiteSpace(r.Purpose) && r.Purpose.Length <= 64 && !r.Purpose.Any(char.IsControl)
        && !string.IsNullOrWhiteSpace(r.IdempotencyKey) && r.IdempotencyKey.Length <= 128
        && (r.Ttl is null || (r.Ttl >= TimeSpan.FromSeconds(1) && r.Ttl <= TimeSpan.FromHours(24)));

    private static PendingAudit ExpiredAudit(Lease lease, string reason) => new(LedgerAudit.SystemActor, LedgerAuditKinds.LeaseExpired, w =>
    {
        w.WriteString("lease_id", lease.LeaseId.ToString("D"));
        w.WriteString("holder", lease.Holder.ToString());
        w.WriteString("pool", lease.Pool.ToString());
        w.WriteNumber("units", lease.Units);
        w.WriteString("reason", reason);
    });

    private LeaseOutcome ReserveCore(LeaseRequest request, LedgerPolicy pol, List<PendingAudit> pending, List<Lease> ended)
    {
        var now = _clock.GetUtcNow();
        if (!Valid(request))
        {
            Reject(request, RejectReason.InvalidRequest, pending);
            return new LeaseRejected(RejectReason.InvalidRequest, null);
        }

        // A retried call returns the same lease; a reused key for something else, or for a lease that has ended, is refused.
        if (_byKey.TryGetValue(request.IdempotencyKey, out var existingId))
        {
            return Replay(request, existingId, pending);
        }

        if (!_pools.TryGetValue(request.Pool, out var pool))
        {
            Reject(request, RejectReason.UnknownPool, pending);
            return new LeaseRejected(RejectReason.UnknownPool, null);
        }

        // Sweep before decide: a crashed holder's stale claim never refuses a live one.
        SweepPool(pool.Id, now, pol, pending, ended);
        DropExpiredWaiters(now);

        var ttl = request.Ttl ?? pol.DefaultTtl;
        if (HeldOf(pool.Id) + request.Units <= LimitOf(pool) && !HasWaiterAhead(pool.Id, request.Priority))
        {
            var lease = Grant(pool, request, Guid.NewGuid(), ttl, now);
            return new LeaseGranted(lease, StateOf(pool));
        }

        if (request.Mode == LeaseMode.Queue)
        {
            if (!pol.QueueEnabled)
            {
                Reject(request, RejectReason.PolicyDenied, pending);
                return new LeaseRejected(RejectReason.PolicyDenied, StateOf(pool));
            }

            var ticket = Guid.NewGuid();
            var waiters = _waiters.TryGetValue(pool.Id, out var list) ? list : _waiters[pool.Id] = [];
            waiters.Add(new Waiter(ticket, request, ttl, ++_arrival, now + ttl));
            _byKey[request.IdempotencyKey] = ticket;
            return new LeaseQueued(ticket, PositionOf(pool.Id, ticket));
        }

        Reject(request, RejectReason.InsufficientCapacity, pending);
        return new LeaseRejected(RejectReason.InsufficientCapacity, StateOf(pool));
    }

    private LeaseOutcome Replay(LeaseRequest request, Guid id, List<PendingAudit> pending)
    {
        if (_leases.TryGetValue(id, out var row))
        {
            var same = row.Lease.Holder.Equals(request.Holder) && row.Lease.Pool == request.Pool && row.Lease.Units == request.Units;
            if (same && row.Lease.HoldsCapacity)
            {
                return new LeaseGranted(row.Lease, StateOf(_pools[row.Lease.Pool]));
            }
        }
        else if (_waiters.Values.SelectMany(w => w).FirstOrDefault(w => w.Ticket == id) is { } waiter
                 && waiter.Request.Holder.Equals(request.Holder) && waiter.Request.Pool == request.Pool && waiter.Request.Units == request.Units)
        {
            return new LeaseQueued(id, PositionOf(request.Pool, id));
        }

        Reject(request, RejectReason.InvalidRequest, pending);
        return new LeaseRejected(RejectReason.InvalidRequest, null);
    }

    private Lease Grant(PoolRow pool, LeaseRequest request, Guid id, TimeSpan ttl, DateTimeOffset now)
    {
        pool.Fence++;
        var lease = new Lease(id, pool.Id, request.Units, request.Holder, pool.Fence, now, now + ttl, LeaseState.Active, null);
        _leases[id] = new LeaseRow(lease, ttl);
        _byKey[request.IdempotencyKey] = id;
        return lease;
    }

    private static void Reject(LeaseRequest request, RejectReason reason, List<PendingAudit> pending)
    {
        var holder = request.Holder ?? LedgerAudit.SystemActor;
        pending.Add(new PendingAudit(holder, LedgerAuditKinds.LeaseRejected, w =>
        {
            w.WriteString("pool", request.Pool?.ToString() ?? "invalid");
            w.WriteNumber("units", request.Units);
            w.WriteString("reason", reason.ToString());
        }));
    }

    private void SweepPool(PoolId pool, DateTimeOffset now, LedgerPolicy pol, List<PendingAudit> pending, List<Lease> ended)
    {
        var lapsed = _leases.Values.Where(l => l.Lease.Pool == pool && l.Lease.HoldsCapacity && l.Lease.ExpiresAt <= now).ToList();
        if (lapsed.Count > pol.MaxExpireBurst)
        {
            AddFinding("sweeper.mass_expiry", pool.ToString(), $"{lapsed.Count} leases lapsed in one pass, above the burst guard of {pol.MaxExpireBurst}; none were expired.", now);
            return;
        }

        foreach (var row in lapsed)
        {
            Expire(row, now, pending, ended);
        }
    }

    private void Expire(LeaseRow row, DateTimeOffset now, List<PendingAudit> pending, List<Lease> ended)
    {
        var wasUnconfirmed = row.Lease.State == LeaseState.Unconfirmed;
        row.Lease = row.Lease with { State = LeaseState.Expired, EndReason = "ttl" };
        ended.Add(row.Lease);
        pending.Add(ExpiredAudit(row.Lease, "ttl"));
        if (wasUnconfirmed)
        {
            // Not confirmed by its holder in time: the ledger stops counting the claim but never kills anything. A human sees it.
            var lease = row.Lease;
            pending.Add(new PendingAudit(LedgerAudit.SystemActor, LedgerAuditKinds.OrphanSuspected, w =>
            {
                w.WriteString("lease_id", lease.LeaseId.ToString("D"));
                w.WriteString("holder", lease.Holder.ToString());
            }));
            AddFinding("orphan.suspected", lease.Pool.ToString(), $"lease {lease.LeaseId:D} of {lease.Holder} was not confirmed after the restart.", now);
        }
    }

    private async Task<Lease> RefreshCoreAsync(Principal? caller, Guid leaseId, long fence, CancellationToken ct)
    {
        var pending = new List<PendingAudit>();
        var ended = new List<Lease>();
        Lease? result = null;
        LeaseLapsedException? lapsed = null;
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (!_leases.TryGetValue(leaseId, out var row))
            {
                lapsed = new LeaseLapsedException(leaseId, "unknown");
            }
            else if (caller is not null && !row.Lease.Holder.Equals(caller))
            {
                throw new LeaseHolderMismatchException(leaseId);
            }
            else if (fence != row.Lease.Fence)
            {
                lapsed = new LeaseLapsedException(leaseId, "fence");
            }
            else if (!row.Lease.HoldsCapacity)
            {
                lapsed = new LeaseLapsedException(leaseId, "ended");
            }
            else if (row.Lease.ExpiresAt <= now)
            {
                // Never revived: a late refresh finds the claim lost, and the capacity goes back to the pool.
                Expire(row, now, pending, ended);
                Promote(row.Lease.Pool, now, pending);
                lapsed = new LeaseLapsedException(leaseId, "expired");
            }
            else
            {
                row.Lease = row.Lease with { State = LeaseState.Active, ExpiresAt = now + row.Ttl };
                result = row.Lease;
            }
        }

        await FlushAsync(pending, ended, ct).ConfigureAwait(false);
        return result ?? throw lapsed!;
    }

    private async Task<Lease> ReleaseCoreAsync(Principal? caller, Guid leaseId, string reason, CancellationToken ct)
    {
        var pending = new List<PendingAudit>();
        Lease result;
        lock (_gate)
        {
            if (!_leases.TryGetValue(leaseId, out var row))
            {
                throw new KeyNotFoundException($"Lease {leaseId:D} is unknown.");
            }

            if (caller is not null && !row.Lease.Holder.Equals(caller))
            {
                throw new LeaseHolderMismatchException(leaseId);
            }

            if (row.Lease.HoldsCapacity)
            {
                row.Lease = row.Lease with { State = LeaseState.Released, EndReason = Clip(reason) };
                Promote(row.Lease.Pool, _clock.GetUtcNow(), pending);
            }

            result = row.Lease;
        }

        await FlushAsync(pending, [], ct).ConfigureAwait(false);
        return result;
    }

    private void Promote(PoolId id, DateTimeOffset now, List<PendingAudit> pending)
    {
        if (!_pools.TryGetValue(id, out var pool) || !_waiters.TryGetValue(id, out var list))
        {
            return;
        }

        DropExpiredWaiters(now);
        while (list.Count > 0)
        {
            var head = list.OrderByDescending(w => w.Request.Priority).ThenBy(w => w.Arrival).First();
            if (HeldOf(id) + head.Request.Units > LimitOf(pool))
            {
                return;
            }

            list.Remove(head);
            Grant(pool, head.Request, head.Ticket, head.Ttl, now);
        }

        _ = pending;
    }

    private void DropExpiredWaiters(DateTimeOffset now)
    {
        foreach (var list in _waiters.Values)
        {
            foreach (var w in list.Where(w => w.Deadline <= now).ToList())
            {
                list.Remove(w);
                _byKey.Remove(w.Request.IdempotencyKey);
            }
        }
    }

    private bool HasWaiterAhead(PoolId id, int priority) =>
        _waiters.TryGetValue(id, out var list) && list.Any(w => w.Request.Priority >= priority);

    private int PositionOf(PoolId id, Guid ticket) =>
        _waiters.TryGetValue(id, out var list)
            ? list.OrderByDescending(w => w.Request.Priority).ThenBy(w => w.Arrival).ToList().FindIndex(w => w.Ticket == ticket) + 1
            : 0;

    private long HeldOf(PoolId id) => _leases.Values.Where(l => l.Lease.Pool == id && l.Lease.HoldsCapacity).Sum(l => l.Lease.Units);

    private static long LimitOf(PoolRow pool) => (long)Math.Floor(pool.Capacity * pool.Overcommit);

    private PoolState StateOf(PoolRow pool) => new(
        pool.Id, pool.Capacity, HeldOf(pool.Id), pool.Headroom,
        _leases.Values.Count(l => l.Lease.Pool == pool.Id && l.Lease.HoldsCapacity),
        _waiters.TryGetValue(pool.Id, out var w) ? w.Count : 0,
        pool.Source);

    private void AddFinding(string code, string subject, string detail, DateTimeOffset at)
    {
        if (!_findings.Any(f => f.Code == code && f.Subject == subject && f.Detail == detail))
        {
            _findings.Add(new LedgerFinding(code, subject, detail, at));
        }
    }

    private static void Change(Principal actor, PoolRow row, string from, PoolCapacity to, List<PendingAudit> pending) =>
        pending.Add(new PendingAudit(actor, LedgerAuditKinds.PoolCapacityChanged, w =>
        {
            w.WriteString("pool", row.Id.ToString());
            w.WriteString("from", from);
            w.WriteString("to", to.CapacityUnits.ToString(CultureInfo.InvariantCulture));
            w.WriteString("source", to.Source);
        }));

    private static async Task<ReconcileVerdict> ReconcileOneAsync(IResourceReconciler reconciler, Lease lease, CancellationToken ct)
    {
        try
        {
            return await reconciler.ConfirmAsync(lease, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A reconciler that fails cannot say the claim is gone: the lease stays unconfirmed until the grace period ends.
            return ReconcileVerdict.Unknown;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Audit and holder notification run after the decision is made; a failing sink must not undo it.")]
    private async Task FlushAsync(List<PendingAudit> pending, List<Lease> ended, CancellationToken ct)
    {
        foreach (var entry in pending)
        {
            try
            {
                await _audit.WriteAsync(entry, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The decision stands; the ledger row is the record.
            }
        }

        foreach (var lease in ended)
        {
            foreach (var holder in _holders.Where(h => h.IsHolder(lease.Holder)))
            {
                try
                {
                    await holder.OnLeaseEndedAsync(lease, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A holder that fails to hear it has already lost the claim.
                }
            }
        }
    }

    private sealed class PoolRow(PoolId id)
    {
        public PoolId Id { get; } = id;

        public long Capacity { get; set; }

        public long Headroom { get; set; }

        public decimal Overcommit { get; set; } = 1.0m;

        public long Fence { get; set; }

        public string Source { get; set; } = "operator";
    }

    private sealed class LeaseRow(Lease lease, TimeSpan ttl)
    {
        public Lease Lease { get; set; } = lease;

        public TimeSpan Ttl { get; } = ttl;
    }

    private sealed record Waiter(Guid Ticket, LeaseRequest Request, TimeSpan Ttl, long Arrival, DateTimeOffset Deadline);

    private sealed class DenyForceReleaseGate : IForceReleaseGate
    {
        public Task<bool> AllowAsync(Principal actor, Lease lease, CancellationToken ct) => Task.FromResult(false);
    }
}
