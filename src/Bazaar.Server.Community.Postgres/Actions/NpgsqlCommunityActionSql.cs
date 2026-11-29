using Npgsql;

namespace Bazaar.Server.Community.Actions;

/// <summary>Statements for <c>community_action</c> (migration community/0003). Constants, so no statement is built from input.</summary>
public static class CommunityActionSqlText
{
    /// <summary>Inserts one row and returns its id. Parameter names match the columns; taint_sources is cast from text.</summary>
    public const string Insert = """
        INSERT INTO community_action
            (agent_id, sponsor_id, platform, action, target_url, body, body_sha256, approval_id, taint_sources, external_id, status)
        VALUES
            (@agent_id, @sponsor_id, @platform, @action, @target_url, @body, @body_sha256, @approval_id, CAST(@taint_sources AS jsonb), @external_id, @status)
        RETURNING id
        """;

    /// <summary>Newest rows first for one agent on one platform. Served by the (agent_id, platform, created_at) index.</summary>
    public const string ListForAgent = """
        SELECT id, agent_id, sponsor_id, platform, action, target_url, body, body_sha256, approval_id,
               taint_sources::text, external_id, status, created_at
        FROM community_action
        WHERE agent_id = @agent_id AND platform = @platform
        ORDER BY created_at DESC, id DESC
        LIMIT @limit
        """;
}

/// <summary>Raw Npgsql over the shared <see cref="NpgsqlDataSource"/>. Every value is a bound parameter.</summary>
public sealed class NpgsqlCommunityActionSql(NpgsqlDataSource dataSource) : ICommunityActionSql
{
    /// <inheritdoc />
    public async Task<long> InsertAsync(CommunityActionRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(CommunityActionSqlText.Insert, conn);
        cmd.Parameters.AddWithValue("agent_id", record.AgentId);
        cmd.Parameters.AddWithValue("sponsor_id", record.SponsorId);
        cmd.Parameters.AddWithValue("platform", record.Platform);
        cmd.Parameters.AddWithValue("action", record.Action.ToString());
        cmd.Parameters.AddWithValue("target_url", OrNull(record.TargetUrl));
        cmd.Parameters.AddWithValue("body", OrNull(record.Body));
        cmd.Parameters.AddWithValue("body_sha256", record.BodySha256 is null ? DBNull.Value : record.BodySha256);
        cmd.Parameters.AddWithValue("approval_id", OrNull(record.ApprovalId));
        cmd.Parameters.AddWithValue("taint_sources", record.TaintSourcesJson);
        cmd.Parameters.AddWithValue("external_id", OrNull(record.ExternalId));
        cmd.Parameters.AddWithValue("status", record.Status);

        var id = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return (long)id!;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CommunityActionRecord>> ListForAgentAsync(string agentId, string platform, int limit, CancellationToken ct)
    {
        var rows = new List<CommunityActionRecord>();

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(CommunityActionSqlText.ListForAgent, conn);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("platform", platform);
        cmd.Parameters.AddWithValue("limit", limit);

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            rows.Add(Map(reader));
        return rows;
    }

    private static object OrNull(string? value) => value is null ? DBNull.Value : value;

    private static CommunityActionRecord Map(NpgsqlDataReader r) => new(
        r.GetInt64(0),
        r.GetString(1),
        r.GetString(2),
        r.GetString(3),
        Enum.Parse<CommunityAction>(r.GetString(4)),
        r.IsDBNull(5) ? null : r.GetString(5),
        r.IsDBNull(6) ? null : r.GetString(6),
        r.IsDBNull(7) ? null : r.GetFieldValue<byte[]>(7),
        r.IsDBNull(8) ? null : r.GetString(8),
        r.GetString(9),
        r.IsDBNull(10) ? null : r.GetString(10),
        r.GetString(11),
        r.GetFieldValue<DateTimeOffset>(12));
}
