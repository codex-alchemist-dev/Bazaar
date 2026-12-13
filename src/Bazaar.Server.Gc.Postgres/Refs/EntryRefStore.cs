using System.Text.Json;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Gc.Refs;
// Required CodeQL Analyze check runs on this head.
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// Postgres-backed <see cref="IEntryRefStore"/> over <c>entry_ref</c>. The snapshot is sealed (doc 63 section 9, class A); its media type is
/// also written to the plain <c>media_type</c> column (class E) because the blob reference graph filters on it in SQL. Rows from before
/// migration gc/0010 hold a plain snapshot and no <c>media_type</c>; they are read as they are stored.
/// </summary>
public sealed class EntryRefStore(NpgsqlDataSource dataSource, IColumnSealer sealer) : IEntryRefStore, IGcMessageRefSource
{
    /// <summary>The seal context of a snapshot: bound to the table, column, the row's key and its GC, so a value cannot be moved to another row.</summary>
    public static ColumnSealContext ContextFor(Guid gcId, long seq, string refKind, string refId) =>
        new("entry_ref", "snapshot", string.Join(':', gcId.ToString("D"), seq.ToString(System.Globalization.CultureInfo.InvariantCulture), refKind, refId), "gc:" + gcId.ToString("D"));

    /// <summary>
    /// How the privileged backfill seals snapshots written before migration gc/0010 (doc 63 section 9, "Append-only tables"). The key is the
    /// four-column primary key; the plain <c>media_type</c> is filled from the old snapshot in the same UPDATE, as the runtime writer does.
    /// </summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "entry_ref", ["gc_id", "seq", "ref_kind", "ref_id"], "snapshot", "snapshot_ct", "snapshot_nonce", "snapshot_key_id",
        [],
        (key, _) => ContextFor(Guid.Parse(key[0]), long.Parse(key[1], System.Globalization.CultureInfo.InvariantCulture), key[2], key[3]),
        [new DerivedColumn("media_type", MediaTypeOf)]);

    // The primary key is (gc_id, seq, ref_kind, ref_id), so ON CONFLICT names the key and DO NOTHING keeps the first snapshot.
    // Rows affected is 1 for a new row and 0 for a repeat.
    internal const string InsertSql = """
        INSERT INTO entry_ref (gc_id, seq, ref_kind, ref_id, snapshot, media_type, snapshot_ct, snapshot_nonce, snapshot_key_id)
        VALUES ($1, $2, $3, $4, NULL, $5, $6, $7, $8)
        ON CONFLICT (gc_id, seq, ref_kind, ref_id) DO NOTHING
        """;

    // COLLATE "C" makes the order byte-wise, so it does not depend on the database's locale.
    private const string _readSql = """
        SELECT ref_kind, ref_id, snapshot::text, snapshot_ct, snapshot_nonce, snapshot_key_id
        FROM entry_ref
        WHERE gc_id = $1 AND seq = $2
        ORDER BY ref_kind COLLATE "C", ref_id COLLATE "C"
        """;

    // One query for a page of messages (doc 01, "read side"): the same order as _readSql.
    private const string _readManySql = """
        SELECT seq, ref_kind, ref_id, snapshot::text, snapshot_ct, snapshot_nonce, snapshot_key_id
        FROM entry_ref
        WHERE gc_id = $1 AND seq = ANY($2)
        ORDER BY seq, ref_kind COLLATE "C", ref_id COLLATE "C"
        """;

    /// <inheritdoc />
    public async Task<bool> InsertAsync(EntryRef entryRef, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entryRef);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entryRef.Seq);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryRef.RefId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryRef.SnapshotJson);
        if (!EntryRefKinds.IsKnown(entryRef.RefKind))
            throw new ArgumentException($"Unknown entry reference kind '{entryRef.RefKind}'.", nameof(entryRef));

        var sealedSnapshot = await SealedJson.SealAsync(
            sealer, entryRef.SnapshotJson, ContextFor(entryRef.GcId, entryRef.Seq, entryRef.RefKind, entryRef.RefId), ct).ConfigureAwait(false);

        await using var cmd = dataSource.CreateCommand(InsertSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = entryRef.GcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = entryRef.Seq });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entryRef.RefKind });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entryRef.RefId });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = MediaTypeOf(entryRef.SnapshotJson) });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedSnapshot.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedSnapshot.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sealedSnapshot.KeyId });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EntryRef>> GetForMessageAsync(Guid gcId, long seq, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seq);

        await using var cmd = dataSource.CreateCommand(_readSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = seq });

        var refs = new List<EntryRef>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var kind = reader.GetString(0);
            var id = reader.GetString(1);
            var snapshot = await SealedJson.ReadAsync(sealer, reader, 2, 3, ContextFor(gcId, seq, kind, id), ct).ConfigureAwait(false);
            refs.Add(new EntryRef(gcId, seq, kind, id, snapshot ?? "{}"));
        }
        return refs;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<long, IReadOnlyList<WireEntryRef>>> GetRefsAsync(Guid gcId, IReadOnlyCollection<long> seqs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(seqs);
        var result = new Dictionary<long, IReadOnlyList<WireEntryRef>>();
        if (seqs.Count == 0)
            return result;

        // Rows are read first and unsealed after the reader closes: unsealing may fetch a key through the same pool.
        var rows = new List<(long Seq, string Kind, string Id, string? Plain, byte[]? Ct, byte[]? Nonce, Guid KeyId)>();
        await using (var cmd = dataSource.CreateCommand(_readManySql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
            cmd.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = [.. seqs.Distinct()] });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetFieldValue<byte[]>(4),
                    reader.IsDBNull(5) ? null : reader.GetFieldValue<byte[]>(5),
                    reader.IsDBNull(6) ? Guid.Empty : reader.GetGuid(6)));
            }
        }

        foreach (var (seq, kind, id, plain, ciphertext, nonce, keyId) in rows)
        {
            var snapshot = plain;
            if (ciphertext is not null)
            {
                var opened = await sealer.OpenAsync(new SealedColumnValue(ciphertext, nonce ?? [], keyId), ContextFor(gcId, seq, kind, id), ct).ConfigureAwait(false);
                snapshot = System.Text.Encoding.UTF8.GetString(opened);
            }

            if (!result.TryGetValue(seq, out var list))
                result[seq] = list = new List<WireEntryRef>();
            ((List<WireEntryRef>)list).Add(new WireEntryRef(kind, id, snapshot ?? "{}"));
        }

        return result;
    }

    /// <summary>The snapshot's top-level <c>mediaType</c> string, or null when it has none (the value is a media type, not content).</summary>
    public static string? MediaTypeOf(string snapshotJson)
    {
        using var doc = JsonDocument.Parse(snapshotJson);
        return doc.RootElement is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty("mediaType", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}

/// <summary>The read side of a host with no column sealer: no message carries attachments on a read.</summary>
internal sealed class NoGcMessageRefSource : IGcMessageRefSource
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyDictionary<long, IReadOnlyList<WireEntryRef>>> GetRefsAsync(Guid gcId, IReadOnlyCollection<long> seqs, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyDictionary<long, IReadOnlyList<WireEntryRef>>>(new Dictionary<long, IReadOnlyList<WireEntryRef>>());
}
