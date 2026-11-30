// Required CodeQL Analyze check runs on this head.
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Model;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>Postgres-backed <see cref="IGcAccessRequestStore"/> over <c>gc_access_request</c> (migration 0008).</summary>
public sealed class GcAccessRequestStore(NpgsqlDataSource dataSource) : IGcAccessRequestStore
{
    // The GC existence check sits in the same statement, so an unknown GC inserts nothing and no race is possible.
    private const string _createSql = """
        INSERT INTO gc_access_request (gc_id, requester)
        SELECT gc_id, $2 FROM gc WHERE gc_id = $1
        RETURNING id
        """;

    private const string _columns = "id, gc_id, requester, status, created_at, decided_by, decided_seq, decided_at";

    private const string _listSql = $"""
        SELECT {_columns}
        FROM gc_access_request
        WHERE gc_id = $1 AND status = 'pending'
        ORDER BY created_at, id
        """;

    private const string _listAllSql = $"""
        SELECT {_columns}
        FROM gc_access_request
        WHERE gc_id = $1 AND status <> 'withdrawn'
        ORDER BY created_at, id
        """;

    private const string _getSql = $"SELECT {_columns} FROM gc_access_request WHERE id = $1";

    // Set once: a resolved request keeps the first seq it was given.
    private const string _setSeqSql = """
        UPDATE gc_access_request SET decided_seq = $2
        WHERE id = $1 AND status IN ('approved', 'denied') AND decided_seq IS NULL
        """;

    // Only an approved request can be revoked, and only once.
    private const string _revokeSql = """
        UPDATE gc_access_request
        SET status = 'revoked', revoked_by = $2, revoked_at = $3
        WHERE id = $1 AND status = 'approved'
        RETURNING id
        """;

    // The status = 'pending' guard makes the transition happen once; a second resolve matches no row.
    private const string _resolveSql = """
        UPDATE gc_access_request
        SET status = $2, decided_by = $3, decided_at = $4
        WHERE id = $1 AND status = 'pending'
        RETURNING id
        """;

    /// <inheritdoc />
    public async Task<Guid> CreateAsync(Guid gcId, Guid requester, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(requester, Guid.Empty);

        await using var cmd = dataSource.CreateCommand(_createSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = requester });
        try
        {
            var id = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return id is Guid created ? created : throw new GcNotFoundException(gcId);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // A simultaneous request by the same principal won the race (index gc_access_request_one_pending): answer with that one.
            await using var find = dataSource.CreateCommand("SELECT id FROM gc_access_request WHERE gc_id = $1 AND requester = $2 AND status = 'pending'");
            find.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
            find.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = requester });
            if (await find.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid existing)
                return existing;
            throw;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<GcAccessRequestRecord>> ListPendingAsync(Guid gcId, CancellationToken ct) => ReadAsync(_listSql, gcId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<GcAccessRequestRecord>> ListAsync(Guid gcId, CancellationToken ct) => ReadAsync(_listAllSql, gcId, ct);

    /// <inheritdoc />
    public async Task<GcAccessRequestRecord?> GetAsync(Guid requestId, CancellationToken ct) =>
        (await ReadAsync(_getSql, requestId, ct).ConfigureAwait(false)) is { Count: > 0 } rows ? rows[0] : null;

    /// <inheritdoc />
    public async Task SetDecidedSeqAsync(Guid requestId, long seq, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_setSeqSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = requestId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = seq });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAsync(Guid requestId, Guid revokedBy, DateTimeOffset revokedAt, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(revokedBy, Guid.Empty);

        await using var cmd = dataSource.CreateCommand(_revokeSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = requestId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = revokedBy });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = revokedAt });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    private async Task<IReadOnlyList<GcAccessRequestRecord>> ReadAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        var rows = new List<GcAccessRequestRecord>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new GcAccessRequestRecord(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.GetString(3),
                reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.IsDBNull(6) ? null : reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<bool> ResolveAsync(Guid requestId, GcAccessDecision decision, Guid decidedBy, DateTimeOffset decidedAt, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(decidedBy, Guid.Empty);
        if (!Enum.IsDefined(decision))
            throw new ArgumentOutOfRangeException(nameof(decision));

        await using var cmd = dataSource.CreateCommand(_resolveSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = requestId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = decision == GcAccessDecision.Approved ? "approved" : "denied" });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = decidedBy });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = decidedAt });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }
}
