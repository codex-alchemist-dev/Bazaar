using Bazaar.Server.Security.Quarantine;
using Npgsql;

namespace Bazaar.Server.Quarantine.Postgres;

/// <summary>
/// <see cref="IQuarantineStore"/> over <c>quarantine_record</c> (migration namespace <c>quarantine</c>). The partial unique index
/// makes <see cref="TryInsertActiveAsync"/> atomic per subject, and the release is one conditional update.
/// </summary>
public sealed class PostgresQuarantineStore(NpgsqlDataSource dataSource) : IQuarantineStore
{
    private const string _columns = "id, subject_kind, subject_id, reason, created_by_id, created_by_kind, released_by_id, released_by_kind";

    private readonly NpgsqlDataSource _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <inheritdoc />
    public async Task<QuarantineRecord?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand($"SELECT {_columns} FROM quarantine_record WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        return await ReadOneAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<QuarantineRecord?> GetActiveAsync(QuarantineSubject subject, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        await using var cmd = _dataSource.CreateCommand(
            $"SELECT {_columns} FROM quarantine_record WHERE subject_kind = $1 AND subject_id = $2 AND released_by_id IS NULL");
        cmd.Parameters.AddWithValue(subject.Kind.ToString());
        cmd.Parameters.AddWithValue(subject.Id);
        return await ReadOneAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> TryInsertActiveAsync(QuarantineRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.ReleasedBy is not null)
        {
            throw new ArgumentException("A record is inserted unreleased.", nameof(record));
        }

        await using var cmd = _dataSource.CreateCommand(
            "INSERT INTO quarantine_record (id, subject_kind, subject_id, reason, created_by_id, created_by_kind) " +
            "VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT DO NOTHING");
        cmd.Parameters.AddWithValue(record.Id);
        cmd.Parameters.AddWithValue(record.Subject.Kind.ToString());
        cmd.Parameters.AddWithValue(record.Subject.Id);
        cmd.Parameters.AddWithValue(record.Reason.ToString());
        cmd.Parameters.AddWithValue(record.CreatedBy.Id);
        cmd.Parameters.AddWithValue(record.CreatedBy.Kind.ToString());
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<QuarantineRecord?> TryReleaseAsync(Guid id, QuarantineActor releasedBy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(releasedBy);
        await using var cmd = _dataSource.CreateCommand(
            "UPDATE quarantine_record SET released_by_id = $2, released_by_kind = $3, released_at = now() " +
            $"WHERE id = $1 AND released_by_id IS NULL RETURNING {_columns}");
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(releasedBy.Id);
        cmd.Parameters.AddWithValue(releasedBy.Kind.ToString());
        return await ReadOneAsync(cmd, ct).ConfigureAwait(false);
    }

    private static async Task<QuarantineRecord?> ReadOneAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var released = reader.IsDBNull(6)
            ? null
            : new QuarantineActor(reader.GetString(6), Enum.Parse<QuarantineActorKind>(reader.GetString(7)));
        return new QuarantineRecord(
            reader.GetGuid(0),
            new QuarantineSubject(Enum.Parse<QuarantineSubjectKind>(reader.GetString(1)), reader.GetString(2)),
            Enum.Parse<QuarantineReason>(reader.GetString(3)),
            new QuarantineActor(reader.GetString(4), Enum.Parse<QuarantineActorKind>(reader.GetString(5))),
            released);
    }
}
