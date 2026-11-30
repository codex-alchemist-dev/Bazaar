using System.Collections.Immutable;
using Bazaar.Server.Security.Readers;
using Npgsql;

namespace Bazaar.Server.ReaderSessions.Postgres;

/// <summary>Postgres <see cref="IHandoverStore"/> over <c>handover</c> (migration 0001). The row is written by intake and read by delivery, which validates it again.</summary>
public sealed class PostgresHandoverStore(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null) : IHandoverStore
{
    private const string _insert =
        "INSERT INTO handover (id, reader_session_id, agent_id, schema_id, status, payload, source_refs, reject_code, reject_detail, created_at) " +
        "VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7, $8, $9, $10)";
    private const string _get =
        "SELECT id, reader_session_id, agent_id, schema_id, status, payload::text, source_refs, reject_code, reject_detail, created_at " +
        "FROM handover WHERE id = $1";
    private const string _release =
        "UPDATE handover SET status = 'released', released_by = $2, released_at = $3 WHERE id = $1 AND status = 'quarantined'";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task SaveAsync(HandoverRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var cmd = dataSource.CreateCommand(_insert);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = record.HandoverId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = record.ReaderSessionId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = record.ReaderAgentId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = record.SchemaId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = StatusText(record.Status) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = record.PayloadJson });
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = record.SourceRefs.IsDefault ? [] : [.. record.SourceRefs] });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = record.Quarantine?.Code.ToString() });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = record.Quarantine?.Detail });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = record.CreatedAt });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<HandoverRecord?> GetAsync(Guid handoverId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_get);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = handoverId });
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var id = r.GetGuid(0);
        var quarantine = r.IsDBNull(7)
            ? null
            : new QuarantineRecord(id, Enum.Parse<HandoverRejectCode>(r.GetString(7)), r.IsDBNull(8) ? string.Empty : r.GetString(8));
        return new HandoverRecord(
            id, r.GetGuid(1), r.GetString(2), r.GetString(3), StatusOf(r.GetString(4)), r.GetString(5),
            [.. r.GetFieldValue<Guid[]>(6)], quarantine, r.GetFieldValue<DateTimeOffset>(9));
    }

    /// <inheritdoc />
    public async Task<bool> ReleaseAsync(Guid handoverId, OwnerPrincipal owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await using var cmd = dataSource.CreateCommand(_release);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = handoverId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = owner.OwnerId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = _time.GetUtcNow() });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    private static string StatusText(HandoverStatus status) => status switch
    {
        HandoverStatus.Accepted => "accepted",
        HandoverStatus.Quarantined => "quarantined",
        HandoverStatus.Released => "released",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown hand-over status."),
    };

    private static HandoverStatus StatusOf(string text) => text switch
    {
        "accepted" => HandoverStatus.Accepted,
        "quarantined" => HandoverStatus.Quarantined,
        "released" => HandoverStatus.Released,
        _ => throw new InvalidOperationException($"Unknown stored hand-over status '{text}'."),
    };
}
