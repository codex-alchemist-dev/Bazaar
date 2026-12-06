using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Npgsql;

namespace Bazaar.Server.Community.Actions;

/// <summary>Statements for <c>community_action</c> (migration community/0003). Constants, so no statement is built from input.</summary>
public static class CommunityActionSqlText
{
    /// <summary>Inserts one row and returns its id. Parameter names match the columns; taint_sources is cast from text.</summary>
    public const string Insert = """
        INSERT INTO community_action
            (agent_id, sponsor_id, platform, action, target_url, body, body_ct, body_nonce, body_key_id, body_sha256, approval_id, taint_sources, external_id, status)
        VALUES
            (@agent_id, @sponsor_id, @platform, @action, @target_url, NULL, @body_ct, @body_nonce, @body_key_id, @body_sha256, @approval_id, CAST(@taint_sources AS jsonb), @external_id, @status)
        RETURNING id
        """;

    /// <summary>Newest rows first for one agent on one platform. Served by the (agent_id, platform, created_at) index.</summary>
    public const string ListForAgent = """
        SELECT id, agent_id, sponsor_id, platform, action, target_url, body, body_sha256, approval_id,
               taint_sources::text, external_id, status, created_at, body_ct, body_nonce, body_key_id
        FROM community_action
        WHERE agent_id = @agent_id AND platform = @platform
        ORDER BY created_at DESC, id DESC
        LIMIT @limit
        """;
}

/// <summary>Raw Npgsql over the shared <see cref="NpgsqlDataSource"/>. Every value is a bound parameter.</summary>
public sealed class NpgsqlCommunityActionSql(NpgsqlDataSource dataSource, IColumnSealer sealer) : ICommunityActionSql
{
    /// <summary>The seal context of a body: bound to the table, column, the body hash as row key and the agent's scope, so a value cannot be moved.</summary>
    public static ColumnSealContext ContextFor(string agentId, byte[] bodySha256) =>
        new("community_action", "body", Convert.ToHexStringLower(bodySha256), "community:" + agentId);

    /// <summary>How the privileged backfill seals bodies written before migration community/0007.</summary>
    public static ColumnBackfillSpec BackfillSpec { get; } = new(
        "community_action", "id", "body", "body_ct", "body_nonce", "body_key_id",
        ["encode(body_sha256, 'hex')", "agent_id"],
        (_, extras) => new ColumnSealContext("community_action", "body", extras[0] ?? string.Empty, "community:" + extras[1]));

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
        if (record.Body is null)
        {
            cmd.Parameters.AddWithValue("body_ct", DBNull.Value);
            cmd.Parameters.AddWithValue("body_nonce", DBNull.Value);
            cmd.Parameters.AddWithValue("body_key_id", DBNull.Value);
        }
        else
        {
            var hash = record.BodySha256 ?? throw new InvalidOperationException("A community action with a body needs its body hash.");
            var sealedBody = await sealer.SealAsync(Encoding.UTF8.GetBytes(record.Body), ContextFor(record.AgentId, hash), ct).ConfigureAwait(false);
            cmd.Parameters.AddWithValue("body_ct", sealedBody.Ciphertext.ToArray());
            cmd.Parameters.AddWithValue("body_nonce", sealedBody.Nonce.ToArray());
            cmd.Parameters.AddWithValue("body_key_id", sealedBody.KeyId);
        }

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
            rows.Add(await MapAsync(reader, ct).ConfigureAwait(false));
        return rows;
    }

    private static object OrNull(string? value) => value is null ? DBNull.Value : value;

    private async Task<CommunityActionRecord> MapAsync(NpgsqlDataReader r, CancellationToken ct)
    {
        var agentId = r.GetString(1);
        var hash = r.IsDBNull(7) ? null : r.GetFieldValue<byte[]>(7);
        string? body;
        if (!r.IsDBNull(13))
        {
            // Sealed row: the body hash is its row key.
            var value = new SealedColumnValue(r.GetFieldValue<byte[]>(13), r.GetFieldValue<byte[]>(14), r.GetGuid(15));
            body = Encoding.UTF8.GetString(await sealer.OpenAsync(value, ContextFor(agentId, hash ?? []), ct).ConfigureAwait(false));
        }
        else
        {
            // A row from before the seal migration, until the backfill seals it.
            body = r.IsDBNull(6) ? null : r.GetString(6);
        }

        return new CommunityActionRecord(
            r.GetInt64(0),
            agentId,
            r.GetString(2),
            r.GetString(3),
            Enum.Parse<CommunityAction>(r.GetString(4)),
            r.IsDBNull(5) ? null : r.GetString(5),
            body,
            hash,
            r.IsDBNull(8) ? null : r.GetString(8),
            r.GetString(9),
            r.IsDBNull(10) ? null : r.GetString(10),
            r.GetString(11),
            r.GetFieldValue<DateTimeOffset>(12));
    }
}
