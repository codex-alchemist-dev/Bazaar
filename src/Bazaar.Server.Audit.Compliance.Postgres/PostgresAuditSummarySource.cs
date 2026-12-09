using Bazaar.Server.Compliance;
using Bazaar.Server.Security.Audit;
using Npgsql;

namespace Bazaar.Server.Audit.Compliance.Postgres;

/// <summary>
/// Bounds for <see cref="PostgresAuditSummarySource"/>. <see cref="MaxVerifyRows"/> caps how many rows one summary re-verifies.
/// </summary>
/// <param name="MaxVerifyRows">Widest sequence span (first to last row in the range) verified in one call. Above it the verdict is "not checked".</param>
public sealed record AuditSummaryOptions(long MaxVerifyRows = 100_000);

/// <summary>
/// Reads the audit chain summary for compliance reports (doc 48 sections 5 and 12): counts by kind family, and a verdict from the
/// existing chain verifier (<see cref="AuditChain.VerifyFrom"/>, which handles Tabula and legacy rows). Never reads or returns a
/// payload, actor or hash into the summary. Read-only: it needs SELECT on <c>audit_log</c>, nothing else.
/// </summary>
public sealed class PostgresAuditSummarySource(NpgsqlDataSource dataSource, AuditSummaryOptions? options = null) : IAuditSummarySource
{
    private readonly long _maxVerifyRows = (options ?? new AuditSummaryOptions()).MaxVerifyRows;

    /// <inheritdoc />
    public async Task<AuditChainSummary> SummariseAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        if (until < from)
            throw new ArgumentException("The range end must not be before its start.", nameof(until));

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        // One snapshot for the counts and the rows verified from them.
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        long total = 0, minSeq = long.MaxValue, maxSeq = 0;
        await using (var cmd = new NpgsqlCommand(
            "SELECT split_part(kind, '.', 1), count(*), min(seq), max(seq) FROM audit_log WHERE ts >= $1 AND ts < $2 GROUP BY 1", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = from.ToUniversalTime() });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = until.ToUniversalTime() });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var family = reader.GetString(0);
                var n = reader.GetInt64(1);
                counts[family.Length == 0 ? "(none)" : family] = n;
                total += n;
                minSeq = Math.Min(minSeq, reader.GetInt64(2));
                maxSeq = Math.Max(maxSeq, reader.GetInt64(3));
            }
        }

        if (total == 0)
            return new AuditChainSummary(0, null, counts);

        var verified = maxSeq - minSeq + 1 > _maxVerifyRows
            ? (bool?)null
            : await VerifyAsync(conn, tx, minSeq, maxSeq, ct).ConfigureAwait(false);
        return new AuditChainSummary(total, verified, counts);
    }

    // Verifies the contiguous rows from minSeq to maxSeq, linked to the row before them (genesis for seq 1).
    private static async Task<bool> VerifyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long minSeq, long maxSeq, CancellationToken ct)
    {
        byte[] startPrev;
        if (minSeq == 1)
        {
            startPrev = AuditChain.GenesisHash;
        }
        else
        {
            await using var prevCmd = new NpgsqlCommand("SELECT hash FROM audit_log WHERE seq = $1", conn, tx);
            prevCmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = minSeq - 1 });
            if (await prevCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not byte[] prev)
                return false; // the row the range links to is missing: the chain is broken
            startPrev = prev;
        }

        var rows = new List<AuditRecord>();
        await using var cmd = new NpgsqlCommand(
            "SELECT seq, ts, actor, kind, payload::text, prev_hash, hash, on_behalf_of, hash_format FROM audit_log WHERE seq >= $1 AND seq <= $2 ORDER BY seq", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = minSeq });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = maxSeq });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new AuditRecord(
                reader.GetInt64(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetFieldValue<byte[]>(5),
                reader.GetFieldValue<byte[]>(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetInt16(8)));
        }

        return AuditChain.VerifyFrom(rows, minSeq, startPrev).IsValid;
    }
}
