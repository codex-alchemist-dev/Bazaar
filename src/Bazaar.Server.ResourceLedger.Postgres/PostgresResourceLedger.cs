using System.Diagnostics.CodeAnalysis;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Npgsql;
using static Bazaar.Server.ResourceLedger.Postgres.LedgerSql;

namespace Bazaar.Server.ResourceLedger.Postgres;

/// <summary>
/// The durable resource ledger (doc 74 sections 6.1 to 6.3 and 6.5) over <c>resource_pool</c> and <c>resource_lease</c>. It has the
/// same semantics as <see cref="InMemoryResourceLedger"/> and passes the same contract tests, but Postgres is the source of truth:
/// <c>Reserve</c> is one transaction that locks the pool row (<c>SELECT ... FOR UPDATE</c>), sweeps that pool's lapsed leases, counts
/// held units and inserts the lease or returns the rejection. The idempotency key has a unique index, so a retried call (or a racing
/// duplicate) returns the same lease. Each grant raises the pool's <c>fence</c>. A lapsed lease is a row in a terminal state and is
/// never revived. If the database cannot be reached, <c>Reserve</c> answers <see cref="RejectReason.LedgerUnavailable"/> (fail closed);
/// nothing is cached in memory as a substitute.
/// </summary>
/// <remarks>
/// Times come from the injected clock and are passed as parameters, so tests can move time; the production clock is the server's,
/// which on a single server is the database host's. Queueing (<see cref="LeaseMode.Queue"/>) needs the queue table of doc 74 section
/// 6.5 (migration 0003, not written yet); until it exists a queue request is answered <see cref="RejectReason.PolicyDenied"/>.
/// </remarks>
public sealed partial class PostgresResourceLedger : IResourceLedger, IResourceLedgerAdmin
{
    private const int _maxText = 128;
    private const int _maxUniqueRetries = 3;

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _clock;
    private readonly ILedgerPolicySource _policy;
    private readonly PgLedgerAudit _audit;
    private readonly IReadOnlyList<ILeaseHolder> _holders;
    private readonly IForceReleaseGate _forceGate;
    private readonly Lock _findingsGate = new();
    private readonly List<LedgerFinding> _findings = [];

    /// <summary>Creates the ledger. A missing gate refuses every force release; a missing policy source takes the shipped defaults.</summary>
    public PostgresResourceLedger(
        NpgsqlDataSource dataSource,
        TimeProvider? clock = null,
        ILedgerPolicySource? policy = null,
        IAuditLog? audit = null,
        IEnumerable<ILeaseHolder>? holders = null,
        IForceReleaseGate? forceGate = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _clock = clock ?? TimeProvider.System;
        _policy = policy ?? new FixedLedgerPolicy();
        _audit = new PgLedgerAudit(audit, _clock);
        _holders = [.. holders ?? []];
        _forceGate = forceGate ?? new DenyForceReleaseGate();
    }

    /// <summary>The findings so far (mass expiry, oversubscribed pools, suspected orphans) in this process. The health probes read them.</summary>
    public IReadOnlyList<LedgerFinding> Findings()
    {
        lock (_findingsGate)
        {
            return [.. _findings];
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
        var fx = new Effects();
        LeaseOutcome outcome;
        try
        {
            outcome = await ReserveWithRetryAsync(request, pol, fx, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            // Fail closed: the caller treats this as a rejection and falls back.
            return new LeaseRejected(RejectReason.LedgerUnavailable, null);
        }

        await FlushAsync(fx, ct).ConfigureAwait(false);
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
    public async Task<Lease?> GetAsync(Guid leaseId, CancellationToken ct)
    {
        await using var cmd = _dataSource.CreateCommand(LeaseWithTtl + "WHERE l.lease_id = $1");
        cmd.Parameters.Add(P(leaseId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadLease(reader) : null;
    }

    /// <inheritdoc />
    public async Task<PoolState> GetPoolAsync(PoolId pool, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pool);
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);
        var row = await ReadPoolAsync(conn, tx, pool, forUpdate: false, ct).ConfigureAwait(false);
        return row is null ? new PoolState(pool, 0, 0, 0, 0, 0, "unknown") : await StateOfAsync(conn, tx, row, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Lease>> ListActiveAsync(CancellationToken ct)
    {
        await using var cmd = _dataSource.CreateCommand(
            LeaseWithTtl + "WHERE l.state IN " + HoldingStates + " ORDER BY l.granted_at, l.lease_id");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<Lease>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadLease(reader));
        }

        return list;
    }

    private static string Clip(string? text) => string.IsNullOrEmpty(text) ? "unspecified" : text.Length > _maxText ? text[.._maxText] : text;

    private static bool Valid(LeaseRequest r) =>
        r.Holder is not null && r.Pool is not null && Enum.IsDefined(r.Pool.Kind)
        && !string.IsNullOrWhiteSpace(r.Pool.DeviceKey) && r.Pool.DeviceKey.Length <= 256
        && r.Units > 0
        && !string.IsNullOrWhiteSpace(r.Purpose) && r.Purpose.Length <= 64 && !r.Purpose.Any(char.IsControl)
        && !string.IsNullOrWhiteSpace(r.IdempotencyKey) && r.IdempotencyKey.Length <= 128
        && (r.Ttl is null || (r.Ttl >= TimeSpan.FromSeconds(1) && r.Ttl <= TimeSpan.FromHours(24)));

    private static PendingAudit ExpiredAudit(Lease lease, string reason) => new(PgLedgerAudit.SystemActor, LedgerAuditKinds.LeaseExpired, w =>
    {
        w.WriteString("lease_id", lease.LeaseId.ToString("D"));
        w.WriteString("holder", lease.Holder.ToString());
        w.WriteString("pool", lease.Pool.ToString());
        w.WriteNumber("units", lease.Units);
        w.WriteString("reason", reason);
    });

    private static PendingAudit Rejected(LeaseRequest request, RejectReason reason) =>
        new(request.Holder ?? PgLedgerAudit.SystemActor, LedgerAuditKinds.LeaseRejected, w =>
        {
            w.WriteString("pool", request.Pool?.ToString() ?? "invalid");
            w.WriteNumber("units", request.Units);
            w.WriteString("reason", reason.ToString());
        });

    private void AddFinding(string code, string subject, string detail, DateTimeOffset at)
    {
        lock (_findingsGate)
        {
            if (!_findings.Any(f => f.Code == code && f.Subject == subject && f.Detail == detail))
            {
                _findings.Add(new LedgerFinding(code, subject, detail, at));
            }
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Audit and holder notification run after the decision is committed; a failing sink must not undo it.")]
    private async Task FlushAsync(Effects fx, CancellationToken ct)
    {
        foreach (var entry in fx.Audits)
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

        foreach (var lease in fx.Ended)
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

    private sealed class DenyForceReleaseGate : IForceReleaseGate
    {
        public Task<bool> AllowAsync(Principal actor, Lease lease, CancellationToken ct) => Task.FromResult(false);
    }
}
