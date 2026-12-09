using Npgsql;

namespace Bazaar.Server.Compliance.Postgres;

/// <summary>
/// SQL-first store for <c>dsr_request</c> (docs/design/48 section 12) over the shared <see cref="NpgsqlDataSource"/>. The table holds ids, codes
/// and counts only. Rows are never deleted: a request record is the proof that a request was handled.
/// </summary>
public sealed class PostgresDsrStore(NpgsqlDataSource dataSource) : IDsrStore
{
    private const string _columns =
        "id, person_id, kind, status, received_at, due_at, requested_by, result_ref, outcome, erasure_key_outcome, erasure_removed, erasure_failed, erasure_tombstones, erasure_complete, closed_at";

    /// <inheritdoc />
    public async Task AddAsync(DataSubjectRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO dsr_request (" + _columns + ") VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15)");
        Bind(cmd, request);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DataSubjectRequest?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT " + _columns + " FROM dsr_request WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    /// <inheritdoc />
    public async Task<bool> TryUpdateAsync(DataSubjectRequest request, DsrStatus expectedStatus, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var cmd = dataSource.CreateCommand(
            "UPDATE dsr_request SET status = $2, result_ref = $3, outcome = $4, erasure_key_outcome = $5, erasure_removed = $6, erasure_failed = $7, " +
            "erasure_tombstones = $8, erasure_complete = $9, closed_at = $10 WHERE id = $1 AND status = $11");
        cmd.Parameters.AddWithValue(request.Id);
        cmd.Parameters.AddWithValue(request.Status.ToString());
        cmd.Parameters.AddWithValue(NullIfNull(request.ResultRef));
        cmd.Parameters.AddWithValue(NullIfNull(request.Outcome));
        cmd.Parameters.AddWithValue(NullIfNull(request.Erasure?.KeyOutcome));
        cmd.Parameters.AddWithValue(NullIfNull(request.Erasure?.ParticipantsRemoved));
        cmd.Parameters.AddWithValue(NullIfNull(request.Erasure?.ParticipantsFailed));
        cmd.Parameters.AddWithValue(NullIfNull(request.Erasure?.TombstonesAppended));
        cmd.Parameters.AddWithValue(NullIfNull(request.Erasure?.Complete));
        cmd.Parameters.AddWithValue(NullIfNull(request.ClosedAt?.ToUniversalTime()));
        cmd.Parameters.AddWithValue(expectedStatus.ToString());
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DataSubjectRequest>> ListAsync(DsrStatus? status, int limit, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT " + _columns + " FROM dsr_request WHERE ($1::text IS NULL OR status = $1) ORDER BY received_at DESC, id LIMIT $2");
        cmd.Parameters.AddWithValue(NullIfNull(status?.ToString()));
        cmd.Parameters.AddWithValue(Math.Clamp(limit, 1, 500));
        return await ReadAllAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DataSubjectRequest>> ListReceivedAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT " + _columns + " FROM dsr_request WHERE received_at >= $1 AND received_at < $2 ORDER BY received_at, id");
        cmd.Parameters.AddWithValue(from.ToUniversalTime());
        cmd.Parameters.AddWithValue(until.ToUniversalTime());
        return await ReadAllAsync(cmd, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<DataSubjectRequest>> ReadAllAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var list = new List<DataSubjectRequest>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(Read(r));
        return list;
    }

    private static object NullIfNull(object? value) => value ?? DBNull.Value;

    private static void Bind(NpgsqlCommand cmd, DataSubjectRequest r)
    {
        cmd.Parameters.AddWithValue(r.Id);
        cmd.Parameters.AddWithValue(r.PersonId);
        cmd.Parameters.AddWithValue(r.Kind.ToString());
        cmd.Parameters.AddWithValue(r.Status.ToString());
        cmd.Parameters.AddWithValue(r.ReceivedAt.ToUniversalTime());
        cmd.Parameters.AddWithValue(r.DueAt.ToUniversalTime());
        cmd.Parameters.AddWithValue(r.RequestedBy);
        cmd.Parameters.AddWithValue(NullIfNull(r.ResultRef));
        cmd.Parameters.AddWithValue(NullIfNull(r.Outcome));
        cmd.Parameters.AddWithValue(NullIfNull(r.Erasure?.KeyOutcome));
        cmd.Parameters.AddWithValue(NullIfNull(r.Erasure?.ParticipantsRemoved));
        cmd.Parameters.AddWithValue(NullIfNull(r.Erasure?.ParticipantsFailed));
        cmd.Parameters.AddWithValue(NullIfNull(r.Erasure?.TombstonesAppended));
        cmd.Parameters.AddWithValue(NullIfNull(r.Erasure?.Complete));
        cmd.Parameters.AddWithValue(NullIfNull(r.ClosedAt?.ToUniversalTime()));
    }

    private static DataSubjectRequest Read(NpgsqlDataReader r)
    {
        DsrErasureSummary? erasure = r.IsDBNull(9)
            ? null
            : new DsrErasureSummary(r.GetString(9), r.GetInt32(10), r.GetInt32(11), r.GetInt32(12), r.GetBoolean(13));
        return new DataSubjectRequest(
            r.GetGuid(0),
            r.GetGuid(1),
            Enum.Parse<DsrKind>(r.GetString(2)),
            r.GetFieldValue<DateTimeOffset>(4),
            r.GetFieldValue<DateTimeOffset>(5),
            Enum.Parse<DsrStatus>(r.GetString(3)),
            r.GetString(6),
            r.IsDBNull(7) ? null : r.GetString(7),
            r.IsDBNull(8) ? null : r.GetString(8),
            erasure,
            r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14));
    }
}
