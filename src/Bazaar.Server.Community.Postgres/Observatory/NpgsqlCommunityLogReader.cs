using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Community.Observatory;

/// <summary>Statements for the Observatory community log. Constants, so no statement is built from input.</summary>
public static class CommunityLogSqlText
{
    /// <summary>
    /// Reads log rows, newest first. The select list is the <see cref="CommunityLogRow"/> columns only, so the body text is
    /// never read. Optional filters are bound parameters: a null value disables that filter.
    /// </summary>
    public const string Select = """
        SELECT id, agent_id, platform, action, target_url, body_sha256, status, created_at, approval_id, external_id
        FROM community_action
        WHERE (@agent_id::text IS NULL OR agent_id = @agent_id::text)
          AND (@platform::text IS NULL OR platform = @platform::text)
          AND (@after_created_at::timestamptz IS NULL OR (created_at, id) < (@after_created_at::timestamptz, @after_id::bigint))
        ORDER BY created_at DESC, id DESC
        LIMIT @limit
        """;
}

/// <summary>Reads the Observatory community log over the shared <see cref="NpgsqlDataSource"/>. Read-only.</summary>
public sealed class NpgsqlCommunityLogReader(NpgsqlDataSource dataSource) : ICommunityLogReader
{
    /// <summary>Returns log rows, newest first, that match the filter.</summary>
    /// <param name="filter">Filter and page size. Null is rejected.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task<IReadOnlyList<CommunityLogRow>> ListAsync(CommunityLogFilter filter, CancellationToken ct = default) =>
        (await ListPageAsync(filter, ct).ConfigureAwait(false)).Rows;

    /// <inheritdoc />
    public async Task<CommunityLogPage> ListPageAsync(CommunityLogFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var rows = new List<CommunityLogRow>();

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(CommunityLogSqlText.Select, conn);
        cmd.Parameters.Add(new NpgsqlParameter("agent_id", NpgsqlDbType.Text) { Value = (object?)filter.AgentId ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("platform", NpgsqlDbType.Text) { Value = (object?)filter.Platform ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("after_created_at", NpgsqlDbType.TimestampTz)
        {
            Value = filter.After is { } a ? a.CreatedAt.ToUniversalTime() : DBNull.Value,
        });
        cmd.Parameters.Add(new NpgsqlParameter("after_id", NpgsqlDbType.Bigint) { Value = filter.After is { } b ? b.Id : DBNull.Value });
        // One extra row tells whether an older page exists without a second query.
        cmd.Parameters.AddWithValue("limit", filter.Limit + 1);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            rows.Add(Map(reader));

        if (rows.Count <= filter.Limit)
            return new CommunityLogPage(rows, null);

        rows.RemoveAt(rows.Count - 1);
        var last = rows[^1];
        return new CommunityLogPage(rows, new CommunityLogPosition(last.CreatedAt, last.Id));
    }

    private static CommunityLogRow Map(NpgsqlDataReader r) => new(
        r.GetInt64(0),
        r.GetString(1),
        r.GetString(2),
        Enum.Parse<CommunityAction>(r.GetString(3)),
        r.IsDBNull(4) ? null : r.GetString(4),
        r.IsDBNull(5) ? null : Convert.ToHexStringLower(r.GetFieldValue<byte[]>(5)),
        r.GetString(6),
        r.GetFieldValue<DateTimeOffset>(7),
        r.IsDBNull(8) ? null : r.GetString(8),
        r.IsDBNull(9) ? null : r.GetString(9));
}
