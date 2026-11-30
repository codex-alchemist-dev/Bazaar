using System.Globalization;
using Cdax.Core;
using Npgsql;
using static Bazaar.Server.ResourceLedger.Postgres.LedgerSql;

namespace Bazaar.Server.ResourceLedger.Postgres;

public sealed partial class PostgresResourceLedger
{
    private const decimal _maxOvercommit = 9999.99m;

    /// <inheritdoc />
    public async Task<Lease> ForceReleaseAsync(Principal actor, Guid leaseId, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var current = await GetAsync(leaseId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException($"Lease {leaseId:D} is unknown.");
        if (!await _forceGate.AllowAsync(actor, current, ct).ConfigureAwait(false))
        {
            throw new ForceReleaseDeniedException(leaseId);
        }

        var fx = new Effects();
        Lease result;
        await using (var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            var (lease, _) = await LockLeaseAsync(conn, tx, leaseId, ct).ConfigureAwait(false);
            if (lease is null)
            {
                throw new KeyNotFoundException($"Lease {leaseId:D} is unknown.");
            }

            if (!lease.HoldsCapacity)
            {
                return lease;
            }

            result = await EndAsync(conn, tx, leaseId, LeaseState.ForceReleased, Clip(reason), _clock.GetUtcNow(), ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        fx.Ended.Add(result);
        fx.Audits.Add(new PendingAudit(actor, LedgerAuditKinds.LeaseForceReleased, w =>
        {
            w.WriteString("lease_id", result.LeaseId.ToString("D"));
            w.WriteString("holder", result.Holder.ToString());
            w.WriteString("reason", Clip(reason));
        }));
        await FlushAsync(fx, ct).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc />
    public async Task BeginRestartReconcileAsync(CancellationToken ct)
    {
        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        var until = _clock.GetUtcNow() + pol.ReconcileGrace;

        // Every active lease keeps holding capacity but must now be re-confirmed by its holder before the grace period ends.
        await using var cmd = _dataSource.CreateCommand("UPDATE resource_lease SET state = 'unconfirmed', expires_at = $1 WHERE state = 'active'");
        cmd.Parameters.Add(P(Micros(until)));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ReconcileSummary> ReconcileAsync(IReadOnlyList<IResourceReconciler> reconcilers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reconcilers);
        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        var unconfirmed = await ListUnconfirmedAsync(ct).ConfigureAwait(false);

        int confirmed = 0, ended = 0, unknown = 0;
        var fx = new Effects();
        foreach (var (lease, ttlMs) in unconfirmed)
        {
            var reconciler = reconcilers.FirstOrDefault(r => r.IsHolder(lease.Holder));
            var verdict = reconciler is null ? ReconcileVerdict.Unknown : await ReconcileOneAsync(reconciler, lease, ct).ConfigureAwait(false);
            var now = _clock.GetUtcNow();
            switch (verdict)
            {
                case ReconcileVerdict.Confirmed:
                    var ttl = ttlMs is { } ms ? TimeSpan.FromMilliseconds(ms) : pol.DefaultTtl;
                    if (await TransitionAsync(lease.LeaseId, "active", Micros(now + ttl), ct).ConfigureAwait(false) is not null)
                    {
                        confirmed++;
                    }

                    break;
                case ReconcileVerdict.Gone:
                    // The holder knows the claim is gone: it ends now and is not an orphan suspicion.
                    if (await TransitionAsync(lease.LeaseId, "expired", null, ct, "gone", now).ConfigureAwait(false) is { } gone)
                    {
                        fx.Ended.Add(gone);
                        fx.Audits.Add(ExpiredAudit(gone, "gone"));
                        ended++;
                    }

                    break;
                default:
                    unknown++;
                    break;
            }
        }

        await FlushAsync(fx, ct).ConfigureAwait(false);
        return new ReconcileSummary(confirmed, ended, unknown);
    }

    /// <inheritdoc />
    public async Task<SweepResult> SweepAsync(CancellationToken ct)
    {
        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        var fx = new Effects();
        (int Expired, int Lapsed) counts;
        await using (var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            counts = await SweepAsync(conn, tx, pol, _clock.GetUtcNow(), null, fx, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        await FlushAsync(fx, ct).ConfigureAwait(false);
        return new SweepResult(counts.Expired, counts.Lapsed, counts.Lapsed > 0 && counts.Expired == 0);
    }

    /// <inheritdoc />
    public async Task ApplyCapacitiesAsync(Principal actor, IReadOnlyList<PoolCapacity> capacities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(capacities);
        var fx = new Effects();
        var now = _clock.GetUtcNow();
        await using (var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            foreach (var cap in capacities.Where(ValidCapacity))
            {
                var overcommit = Math.Round(cap.Overcommit, 2);
                var row = await ReadPoolAsync(conn, tx, cap.Pool, forUpdate: true, ct).ConfigureAwait(false);
                if (row is null)
                {
                    fx.Audits.Add(Change(actor, cap.Pool, "none", cap));
                }
                else if (row.Capacity != cap.CapacityUnits || row.Overcommit != overcommit || row.Source != cap.Source)
                {
                    fx.Audits.Add(Change(actor, cap.Pool, row.Capacity.ToString(CultureInfo.InvariantCulture), cap));
                }

                await using (var upsert = Command(
                    conn, tx,
                    "INSERT INTO resource_pool (kind, device_key, capacity, headroom, overcommit, source, updated_at) VALUES ($1, $2, $3, $4, $5, $6, $7) " +
                    "ON CONFLICT (kind, device_key) DO UPDATE SET capacity = EXCLUDED.capacity, headroom = EXCLUDED.headroom, " +
                    "overcommit = EXCLUDED.overcommit, source = EXCLUDED.source, updated_at = EXCLUDED.updated_at",
                    P(PoolId.KindName(cap.Pool.Kind)), P(cap.Pool.DeviceKey), P(cap.CapacityUnits), P(cap.HeadroomUnits), P(overcommit), P(cap.Source), P(Micros(now))))
                {
                    await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                var held = await HeldAsync(conn, tx, cap.Pool, ct).ConfigureAwait(false);
                if (held > LimitOf(cap.CapacityUnits, overcommit))
                {
                    // A shrink never revokes a holder: new grants are refused and a finding says so.
                    AddFinding("pool.oversubscribed", cap.Pool.ToString(), $"held {held} units exceeds the limit {LimitOf(cap.CapacityUnits, overcommit)}.", now);
                }
            }

            // A pool the profile no longer lists (the device is gone) drops to zero. Holders stay; nothing new is granted.
            var listed = capacities.Select(c => c.Pool).ToHashSet();
            foreach (var row in await ProfilePoolsAsync(conn, tx, ct).ConfigureAwait(false))
            {
                if (listed.Contains(row.Id) || row.Capacity == 0)
                {
                    continue;
                }

                fx.Audits.Add(Change(actor, row.Id, row.Capacity.ToString(CultureInfo.InvariantCulture), new PoolCapacity(row.Id, 0, row.Headroom, row.Overcommit, "profile:removed")));
                await using var drop = Command(
                    conn, tx, "UPDATE resource_pool SET capacity = 0, source = 'profile:removed', updated_at = $3 WHERE kind = $1 AND device_key = $2",
                    P(PoolId.KindName(row.Id.Kind)), P(row.Id.DeviceKey), P(Micros(now)));
                await drop.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        await FlushAsync(fx, ct).ConfigureAwait(false);
    }

    private static bool ValidCapacity(PoolCapacity cap) =>
        cap is not null && cap.Pool is not null && Enum.IsDefined(cap.Pool.Kind) && !string.IsNullOrWhiteSpace(cap.Pool.DeviceKey)
        && cap.CapacityUnits >= 0 && cap.HeadroomUnits >= 0 && cap.Overcommit >= 1.0m && cap.Overcommit <= _maxOvercommit
        && !string.IsNullOrWhiteSpace(cap.Source);

    private static PendingAudit Change(Principal actor, PoolId pool, string from, PoolCapacity to) =>
        new(actor, LedgerAuditKinds.PoolCapacityChanged, w =>
        {
            w.WriteString("pool", pool.ToString());
            w.WriteString("from", from);
            w.WriteString("to", to.CapacityUnits.ToString(CultureInfo.InvariantCulture));
            w.WriteString("source", to.Source);
        });

    private static async Task<List<PoolRow>> ProfilePoolsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = Command(
            conn, tx,
            "SELECT kind, device_key, capacity, headroom, overcommit, fence, source FROM resource_pool WHERE source LIKE 'profile:%' FOR UPDATE");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<PoolRow>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var kind = PoolId.ParseKind(reader.GetString(0)) ?? throw new InvalidOperationException("A stored pool names an unknown resource kind.");
            rows.Add(new PoolRow(new PoolId(kind, reader.GetString(1)), reader.GetInt64(2), reader.GetInt64(3), reader.GetDecimal(4), reader.GetInt64(5), reader.GetString(6)));
        }

        return rows;
    }

    private async Task<List<(Lease Lease, long? TtlMs)>> ListUnconfirmedAsync(CancellationToken ct)
    {
        await using var cmd = _dataSource.CreateCommand(LeaseWithTtl + "WHERE l.state = 'unconfirmed' ORDER BY l.granted_at, l.lease_id");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<(Lease, long?)>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add((ReadLease(reader), reader.IsDBNull(10) ? null : reader.GetInt64(10)));
        }

        return list;
    }

    /// <summary>
    /// Moves one unconfirmed lease to <paramref name="state"/>. Null when the lease is no longer unconfirmed (a refresh, a release or a
    /// sweep got there first).
    /// </summary>
    private async Task<Lease?> TransitionAsync(Guid leaseId, string state, DateTimeOffset? expiresAt, CancellationToken ct, string? endReason = null, DateTimeOffset? endedAt = null)
    {
        await using var cmd = _dataSource.CreateCommand(
            "UPDATE resource_lease SET state = $2, expires_at = COALESCE($3, expires_at), end_reason = $4, ended_at = $5 " +
            "WHERE lease_id = $1 AND state = 'unconfirmed'" + ReturningLease);
        cmd.Parameters.Add(P(leaseId));
        cmd.Parameters.Add(P(state));
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = expiresAt });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = endReason });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = endedAt is { } at ? Micros(at) : null });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadLease(reader) : null;
    }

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
}
