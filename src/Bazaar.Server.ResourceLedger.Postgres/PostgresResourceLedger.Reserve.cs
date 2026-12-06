using Npgsql;
using static Bazaar.Server.ResourceLedger.Postgres.LedgerSql;

namespace Bazaar.Server.ResourceLedger.Postgres;

public sealed partial class PostgresResourceLedger
{
    private sealed record PoolRow(PoolId Id, long Capacity, long Headroom, decimal Overcommit, long Fence, string Source);

    private async Task<LeaseOutcome> ReserveWithRetryAsync(LeaseRequest request, LedgerPolicy pol, Effects fx, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ReserveOnceAsync(request, pol, fx, ct).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == UniqueViolation && attempt < _maxUniqueRetries)
            {
                // Two callers raced on one idempotency key: the loser retries and finds the winner's lease.
                fx.Clear();
            }
        }
    }

    private async Task<LeaseOutcome> ReserveOnceAsync(LeaseRequest request, LedgerPolicy pol, Effects fx, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        if (!Valid(request))
        {
            fx.Audits.Add(Rejected(request, RejectReason.InvalidRequest));
            return new LeaseRejected(RejectReason.InvalidRequest, null);
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // The pool row is the lock every reserve of a pool serializes on.
        var pool = await ReadPoolAsync(conn, tx, request.Pool, forUpdate: true, ct).ConfigureAwait(false);

        // A retried call returns the same lease; a reused key for something else, or for a lease that has ended, is refused.
        if (await FindByKeyAsync(conn, tx, request.IdempotencyKey, ct).ConfigureAwait(false) is { } existing)
        {
            return await ReplayAsync(conn, tx, request, existing, fx, ct).ConfigureAwait(false);
        }

        if (pool is null)
        {
            fx.Audits.Add(Rejected(request, RejectReason.UnknownPool));
            return new LeaseRejected(RejectReason.UnknownPool, null);
        }

        // Sweep before decide: a crashed holder's stale claim never refuses a live one.
        await SweepAsync(conn, tx, pol, now, pool.Id, fx, ct).ConfigureAwait(false);

        var held = await HeldAsync(conn, tx, pool.Id, ct).ConfigureAwait(false);
        var ttl = request.Ttl ?? pol.DefaultTtl;
        if (held + request.Units <= LimitOf(pool.Capacity, pool.Overcommit))
        {
            var lease = await GrantAsync(conn, tx, pool, request, ttl, now, ct).ConfigureAwait(false);
            var state = await StateOfAsync(conn, tx, pool with { Fence = lease.Fence }, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new LeaseGranted(lease, state);
        }

        var full = await StateOfAsync(conn, tx, pool, ct).ConfigureAwait(false);
        var reason = request.Mode == LeaseMode.Queue ? RejectReason.PolicyDenied : RejectReason.InsufficientCapacity;
        fx.Audits.Add(Rejected(request, reason));

        // The sweep above is kept even when the answer is a rejection.
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new LeaseRejected(reason, full);
    }

    private static async Task<LeaseOutcome> ReplayAsync(NpgsqlConnection conn, NpgsqlTransaction tx, LeaseRequest request, Lease existing, Effects fx, CancellationToken ct)
    {
        var same = existing.Holder.Equals(request.Holder) && existing.Pool == request.Pool && existing.Units == request.Units;
        if (same && existing.HoldsCapacity)
        {
            var pool = await ReadPoolAsync(conn, tx, existing.Pool, forUpdate: false, ct).ConfigureAwait(false);
            return new LeaseGranted(existing, pool is null ? new PoolState(existing.Pool, 0, 0, 0, 0, 0, "unknown") : await StateOfAsync(conn, tx, pool, ct).ConfigureAwait(false));
        }

        fx.Audits.Add(Rejected(request, RejectReason.InvalidRequest));
        return new LeaseRejected(RejectReason.InvalidRequest, null);
    }

    private static async Task<Lease?> FindByKeyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string key, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, "SELECT " + LeaseColumns + " FROM resource_lease l WHERE l.idempotency_key = $1", P(key));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadLease(reader) : null;
    }

    private static async Task<Lease> GrantAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PoolRow pool, LeaseRequest request, TimeSpan ttl, DateTimeOffset now, CancellationToken ct)
    {
        var kind = PoolId.KindName(pool.Id.Kind);
        long fence;
        await using (var bump = Command(
            conn, tx, "UPDATE resource_pool SET fence = fence + 1, updated_at = $3 WHERE kind = $1 AND device_key = $2 RETURNING fence",
            P(kind), P(pool.Id.DeviceKey), P(Micros(now))))
        {
            fence = Convert.ToInt64(await bump.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }

        var id = Guid.NewGuid();
        var granted = Micros(now);
        var expires = Micros(now + ttl);
        await using (var insert = Command(
            conn, tx,
            "INSERT INTO resource_lease (lease_id, kind, device_key, units, holder, mode, state, fence, idempotency_key, granted_at, expires_at) " +
            "VALUES ($1, $2, $3, $4, $5, 'exclusive', 'active', $6, $7, $8, $9)",
            P(id), P(kind), P(pool.Id.DeviceKey), P(request.Units), P(request.Holder.ToString()), P(fence), P(request.IdempotencyKey), P(granted), P(expires)))
        {
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var keep = Command(conn, tx, "INSERT INTO resource_lease_ttl (lease_id, ttl_ms) VALUES ($1, $2)", P(id), P((long)ttl.TotalMilliseconds)))
        {
            await keep.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return new Lease(id, pool.Id, request.Units, request.Holder, fence, granted, expires, LeaseState.Active, null);
    }

    private static async Task<PoolRow?> ReadPoolAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PoolId pool, bool forUpdate, CancellationToken ct)
    {
        await using var cmd = Command(
            conn, tx,
            "SELECT capacity, headroom, overcommit, fence, source FROM resource_pool WHERE kind = $1 AND device_key = $2" + (forUpdate ? " FOR UPDATE" : string.Empty),
            P(PoolId.KindName(pool.Kind)), P(pool.DeviceKey));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new PoolRow(pool, reader.GetInt64(0), reader.GetInt64(1), reader.GetDecimal(2), reader.GetInt64(3), reader.GetString(4))
            : null;
    }

    private static async Task<long> HeldAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PoolId pool, CancellationToken ct)
    {
        await using var cmd = Command(
            conn, tx, "SELECT COALESCE(sum(units), 0)::bigint FROM resource_lease WHERE kind = $1 AND device_key = $2 AND state IN " + HoldingStates,
            P(PoolId.KindName(pool.Kind)), P(pool.DeviceKey));
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<PoolState> StateOfAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PoolRow pool, CancellationToken ct)
    {
        await using var cmd = Command(
            conn, tx,
            "SELECT COALESCE(sum(units), 0)::bigint, count(*)::int FROM resource_lease WHERE kind = $1 AND device_key = $2 AND state IN " + HoldingStates,
            P(PoolId.KindName(pool.Id.Kind)), P(pool.Id.DeviceKey));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);

        // Waiters is always zero: the queue table is not written yet.
        return new PoolState(pool.Id, pool.Capacity, reader.GetInt64(0), pool.Headroom, reader.GetInt32(1), 0, pool.Source);
    }

    /// <summary>
    /// Expires the lapsed leases of one pool (or of every pool when <paramref name="pool"/> is null). A pass that would expire more than
    /// the burst guard allows expires none and raises a finding: a mass expiry is a clock fault until proven otherwise. Returns
    /// <c>(expired, lapsed)</c>.
    /// </summary>
    private async Task<(int Expired, int Lapsed)> SweepAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, LedgerPolicy pol, DateTimeOffset now, PoolId? pool, Effects fx, CancellationToken ct)
    {
        var scope = pool is null ? string.Empty : " AND kind = $2 AND device_key = $3";
        var args = new List<NpgsqlParameter> { P(Micros(now)) };
        if (pool is not null)
        {
            args.Add(P(PoolId.KindName(pool.Kind)));
            args.Add(P(pool.DeviceKey));
        }

        var lapsed = new List<(Guid Id, string State)>();
        await using (var find = Command(
            conn, tx, "SELECT lease_id, state FROM resource_lease WHERE state IN " + HoldingStates + " AND expires_at <= $1" + scope + " ORDER BY lease_id FOR UPDATE",
            [.. args]))
        {
            await using var reader = await find.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                lapsed.Add((reader.GetGuid(0), reader.GetString(1)));
            }
        }

        if (lapsed.Count == 0)
        {
            return (0, 0);
        }

        if (lapsed.Count > pol.MaxExpireBurst)
        {
            AddFinding("sweeper.mass_expiry", pool?.ToString() ?? "ledger", $"{lapsed.Count} leases lapsed in one pass, above the burst guard of {pol.MaxExpireBurst}; none were expired.", now);
            return (0, lapsed.Count);
        }

        var unconfirmed = lapsed.Where(l => l.State == "unconfirmed").Select(l => l.Id).ToHashSet();
        await using var expire = Command(
            conn, tx,
            "UPDATE resource_lease SET state = 'expired', ended_at = $2, end_reason = 'ttl' WHERE lease_id = ANY($1)" + ReturningLease,
            P(lapsed.Select(l => l.Id).ToArray()), P(Micros(now)));
        await using var ended = await expire.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await ended.ReadAsync(ct).ConfigureAwait(false))
        {
            var lease = ReadLease(ended);
            fx.Ended.Add(lease);
            fx.Audits.Add(ExpiredAudit(lease, "ttl"));
            if (unconfirmed.Contains(lease.LeaseId))
            {
                // Not confirmed by its holder in time: the ledger stops counting the claim but never kills anything. A human sees it.
                fx.Audits.Add(OrphanAudit(lease));
                AddFinding("orphan.suspected", lease.Pool.ToString(), $"lease {lease.LeaseId:D} of {lease.Holder} was not confirmed after the restart.", now);
            }
        }

        return (lapsed.Count, lapsed.Count);
    }
}
