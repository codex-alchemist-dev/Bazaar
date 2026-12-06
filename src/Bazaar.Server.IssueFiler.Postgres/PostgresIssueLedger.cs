using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.IssueFiler.Postgres;

/// <summary>
/// The Postgres ledger (doc 70 section 6.2). Each append inserts the row and an audit entry carrying its digest in one transaction, so the
/// audit chain (Cdax.Tabula) anchors the ledger and this table keeps no chain of its own. The table rejects UPDATE, DELETE and TRUNCATE.
/// </summary>
public sealed class PostgresIssueLedger(NpgsqlDataSource dataSource, ITransactionalAuditLog audit) : IIssueLedgerWriter, IIssueLedgerReader
{
    private const string _columns =
        "seq, at, fingerprint, signal_kind, source_id, event, sink_id, destination, external_id, url, template_version, reason, actor, detail_hash, digest";

    /// <inheritdoc />
    public async ValueTask<LedgerEntry> AppendAsync(LedgerAppend entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!LedgerEvents.All.Contains(entry.Event))
        {
            throw new ArgumentException($"Unknown ledger event '{entry.Event}'.", nameof(entry));
        }

        if (!entry.DetailHash.IsEmpty && entry.DetailHash.Length != 32)
        {
            throw new ArgumentException("The detail hash must be 32 bytes (SHA-256).", nameof(entry));
        }

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var draft = new LedgerEntry(
            0, entry.At.ToUniversalTime(), entry.Fingerprint, entry.SignalKind, entry.SourceId, entry.Event, entry.SinkId, entry.Destination,
            entry.ExternalId, entry.Url, entry.TemplateVersion, entry.Reason, entry.Actor.ToString(), entry.DetailHash, default);
        var digest = LedgerDigest.Compute(draft);

        await using var insert = new NpgsqlCommand(
            "INSERT INTO issue_ledger (at, fingerprint, signal_kind, source_id, event, sink_id, destination, external_id, url, " +
            "template_version, reason, actor, detail_hash, digest) " +
            "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14) RETURNING seq",
            conn,
            tx)
        {
            Parameters =
            {
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = draft.At },
                new NpgsqlParameter { Value = draft.Fingerprint },
                new NpgsqlParameter { Value = draft.SignalKind },
                new NpgsqlParameter { Value = draft.SourceId },
                new NpgsqlParameter { Value = draft.Event },
                Nullable(draft.SinkId),
                Nullable(draft.Destination),
                Nullable(draft.ExternalId),
                Nullable(draft.Url),
                Nullable(draft.TemplateVersion),
                Nullable(draft.Reason),
                new NpgsqlParameter { Value = draft.Actor },
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = draft.DetailHash.IsEmpty ? DBNull.Value : draft.DetailHash.ToArray() },
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bytea, Value = digest },
            },
        };

        long seq;
        try
        {
            seq = (long)(await insert.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            await audit.AppendInTransactionAsync(conn, tx, AuditRow(draft, seq, digest), ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new LedgerConflictException("An issue was already filed for this fingerprint, sink and destination.", ex);
        }

        return draft with { Seq = seq, Digest = digest };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LedgerEntry> ReadAsync(LedgerQuery query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_columns} FROM issue_ledger WHERE seq > $1 AND ($2::text IS NULL OR fingerprint = $2) AND ($3::text IS NULL OR event = $3) " +
            "ORDER BY seq LIMIT $4");
        cmd.Parameters.AddWithValue(query.AfterSeq);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)query.Fingerprint ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)query.Event ?? DBNull.Value });
        cmd.Parameters.AddWithValue(Math.Clamp(query.Limit, 1, 10_000));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            yield return Read(reader);
        }
    }

    /// <inheritdoc />
    public async ValueTask<LedgerProof> ProveAsync(long seq, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM issue_ledger WHERE seq = $1");
        cmd.Parameters.AddWithValue(seq);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new KeyNotFoundException($"No ledger row {seq}.");
        }

        var row = Read(reader);
        return new LedgerProof(seq, row.Digest, LedgerDigest.Compute(row).AsSpan().SequenceEqual(row.Digest.Span));
    }

    /// <summary>Re-computes every stored digest. Returns the sequence number of the first row that does not match, or null when all match.</summary>
    /// <param name="ct">Cancellation.</param>
    public async ValueTask<long?> VerifyDigestsAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM issue_ledger ORDER BY seq");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = Read(reader);
            if (!LedgerDigest.Compute(row).AsSpan().SequenceEqual(row.Digest.Span))
            {
                return row.Seq;
            }
        }

        return null;
    }

    private static AuditEntry AuditRow(LedgerEntry row, long seq, byte[] digest)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("seq", seq);
            w.WriteString("event", row.Event);
            w.WriteString("fingerprint", row.Fingerprint);
            w.WriteString("digest", Convert.ToHexStringLower(digest));
            w.WriteEndObject();
        }

        return new AuditEntry(row.At, row.Actor, "issuefiler.ledger.appended", System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
    }

    private static NpgsqlParameter Nullable(string? value) => new() { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)value ?? DBNull.Value };

    private static LedgerEntry Read(NpgsqlDataReader r) => new(
        r.GetInt64(0),
        r.GetFieldValue<DateTimeOffset>(1),
        r.GetString(2),
        r.GetString(3),
        r.GetString(4),
        r.GetString(5),
        r.IsDBNull(6) ? null : r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        r.IsDBNull(8) ? null : r.GetString(8),
        r.IsDBNull(9) ? null : r.GetString(9),
        r.IsDBNull(10) ? null : r.GetString(10),
        r.IsDBNull(11) ? null : r.GetString(11),
        r.GetString(12),
        r.IsDBNull(13) ? default : (byte[])r[13],
        (byte[])r[14]);
}
