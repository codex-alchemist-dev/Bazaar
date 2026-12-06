using Cdax.Core;
using Npgsql;
using static Bazaar.Server.ResourceLedger.Postgres.LedgerSql;

namespace Bazaar.Server.ResourceLedger.Postgres;

public sealed partial class PostgresResourceLedger
{
    private async Task<Lease> RefreshCoreAsync(Principal? caller, Guid leaseId, long fence, CancellationToken ct)
    {
        var pol = await _policy.GetAsync(ct).ConfigureAwait(false);
        var fx = new Effects();
        Lease? result = null;
        LeaseLapsedException? lapsed = null;
        var now = _clock.GetUtcNow();
        await using (var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
        await using (var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            var (lease, ttlMs) = await LockLeaseAsync(conn, tx, leaseId, ct).ConfigureAwait(false);
            if (lease is null)
            {
                lapsed = new LeaseLapsedException(leaseId, "unknown");
            }
            else if (caller is not null && !lease.Holder.Equals(caller))
            {
                throw new LeaseHolderMismatchException(leaseId);
            }
            else if (fence != lease.Fence)
            {
                lapsed = new LeaseLapsedException(leaseId, "fence");
            }
            else if (!lease.HoldsCapacity)
            {
                lapsed = new LeaseLapsedException(leaseId, "ended");
            }
            else if (lease.ExpiresAt <= now)
            {
                // Never revived: a late refresh finds the claim lost, and the capacity goes back to the pool. The expiry is committed
                // before the exception is thrown.
                var ended = await EndAsync(conn, tx, leaseId, LeaseState.Expired, "ttl", now, ct).ConfigureAwait(false);
                fx.Ended.Add(ended);
                fx.Audits.Add(ExpiredAudit(ended, "ttl"));
                if (lease.State == LeaseState.Unconfirmed)
                {
                    fx.Audits.Add(OrphanAudit(ended));
                    AddFinding("orphan.suspected", ended.Pool.ToString(), $"lease {ended.LeaseId:D} of {ended.Holder} was not confirmed after the restart.", now);
                }

                lapsed = new LeaseLapsedException(leaseId, "expired");
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                var ttl = ttlMs is { } ms ? TimeSpan.FromMilliseconds(ms) : pol.DefaultTtl;
                await using var cmd = Command(
                    conn, tx, "UPDATE resource_lease SET state = 'active', expires_at = $2 WHERE lease_id = $1" + ReturningLease,
                    P(leaseId), P(Micros(now + ttl)));
                await using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    await reader.ReadAsync(ct).ConfigureAwait(false);
                    result = ReadLease(reader);
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
        }

        await FlushAsync(fx, ct).ConfigureAwait(false);
        return result ?? throw lapsed!;
    }

    private async Task<Lease> ReleaseCoreAsync(Principal? caller, Guid leaseId, string reason, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var (lease, _) = await LockLeaseAsync(conn, tx, leaseId, ct).ConfigureAwait(false);
        if (lease is null)
        {
            throw new KeyNotFoundException($"Lease {leaseId:D} is unknown.");
        }

        if (caller is not null && !lease.Holder.Equals(caller))
        {
            throw new LeaseHolderMismatchException(leaseId);
        }

        if (!lease.HoldsCapacity)
        {
            // Idempotent: releasing an ended lease returns the stored record.
            return lease;
        }

        var ended = await EndAsync(conn, tx, leaseId, LeaseState.Released, Clip(reason), _clock.GetUtcNow(), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return ended;
    }

    /// <summary>Reads a lease and locks its row until the transaction ends. Null when unknown.</summary>
    private static async Task<(Lease? Lease, long? TtlMs)> LockLeaseAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid leaseId, CancellationToken ct)
    {
        await using var cmd = Command(conn, tx, LeaseWithTtl + "WHERE l.lease_id = $1 FOR UPDATE OF l", P(leaseId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? (ReadLease(reader), reader.IsDBNull(10) ? null : reader.GetInt64(10)) : (null, null);
    }

    private static async Task<Lease> EndAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid leaseId, LeaseState state, string reason, DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = Command(
            conn, tx, "UPDATE resource_lease SET state = $2, end_reason = $3, ended_at = $4 WHERE lease_id = $1" + ReturningLease,
            P(leaseId), P(Name(state)), P(reason), P(Micros(now)));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return ReadLease(reader);
    }

    private static PendingAudit OrphanAudit(Lease lease) => new(PgLedgerAudit.SystemActor, LedgerAuditKinds.OrphanSuspected, w =>
    {
        w.WriteString("lease_id", lease.LeaseId.ToString("D"));
        w.WriteString("holder", lease.Holder.ToString());
    });
}
