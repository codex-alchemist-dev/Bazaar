using Bazaar.Server.Gc.Refs;
// Required CodeQL Analyze check runs on this head.
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>Postgres-backed <see cref="IEntryRefStore"/> over <c>entry_ref</c>.</summary>
public sealed class EntryRefStore(NpgsqlDataSource dataSource) : IEntryRefStore
{
    // The primary key is (gc_id, seq, ref_kind, ref_id), so ON CONFLICT names the key and DO NOTHING keeps the first snapshot.
    // Rows affected is 1 for a new row and 0 for a repeat.
    private const string _insertSql = """
        INSERT INTO entry_ref (gc_id, seq, ref_kind, ref_id, snapshot)
        VALUES ($1, $2, $3, $4, $5::jsonb)
        ON CONFLICT (gc_id, seq, ref_kind, ref_id) DO NOTHING
        """;

    // COLLATE "C" makes the order byte-wise, so it does not depend on the database's locale.
    private const string _readSql = """
        SELECT ref_kind, ref_id, snapshot::text
        FROM entry_ref
        WHERE gc_id = $1 AND seq = $2
        ORDER BY ref_kind COLLATE "C", ref_id COLLATE "C"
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

        await using var cmd = dataSource.CreateCommand(_insertSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = entryRef.GcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = entryRef.Seq });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entryRef.RefKind });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entryRef.RefId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entryRef.SnapshotJson });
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
            refs.Add(new EntryRef(gcId, seq, reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return refs;
    }
}
