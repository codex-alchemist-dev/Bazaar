using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.CredentialBroker.Wag.Postgres;

/// <summary>
/// <see cref="IWagGrantStore"/> over <c>broker_wag_grant_detail</c>, joined to the active row of <c>broker_agent_grant</c> by grant id, so a
/// revoked base grant has no detail. A database error throws and the handler refuses (fail closed). An unreadable row (bad JSON, a token
/// endpoint that is not an absolute URI) throws as well, never "granted".
/// </summary>
public sealed class PostgresWagGrantStore(NpgsqlDataSource dataSource, TimeProvider? timeProvider = null) : IWagGrantStore
{
    private const string _select =
        "SELECT d.as_issuer, d.token_endpoint, d.resources::text, d.scopes::text, d.include_nickname, d.include_roles " +
        "FROM broker_wag_grant_detail d JOIN broker_agent_grant g ON g.grant_id = d.grant_id " +
        "WHERE g.agent_id = $1 AND g.service = $2 AND g.revoked_at IS NULL";
    private const string _upsert =
        "INSERT INTO broker_wag_grant_detail (grant_id, as_issuer, token_endpoint, resources, scopes, include_nickname, include_roles, written_at) " +
        "VALUES ($1, $2, $3, $4::jsonb, $5::jsonb, $6, $7, $8) " +
        "ON CONFLICT (grant_id) DO UPDATE SET as_issuer = EXCLUDED.as_issuer, token_endpoint = EXCLUDED.token_endpoint, resources = EXCLUDED.resources, " +
        "scopes = EXCLUDED.scopes, include_nickname = EXCLUDED.include_nickname, include_roles = EXCLUDED.include_roles, written_at = EXCLUDED.written_at";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<WagGrantDetail?> GetAsync(string agentId, string service, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        await using var cmd = dataSource.CreateCommand(_select);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = service });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        if (!Uri.TryCreate(reader.GetString(1), UriKind.Absolute, out var endpoint))
        {
            throw new InvalidOperationException("The stored WAG token endpoint is not an absolute URI.");
        }

        return new WagGrantDetail(reader.GetString(0), endpoint, ReadList(reader.GetString(2)), ReadList(reader.GetString(3)), reader.GetBoolean(4), reader.GetBoolean(5));
    }

    /// <inheritdoc />
    public async Task SaveAsync(Guid grantId, WagGrantDetail detail, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(detail);
        if (grantId == Guid.Empty)
        {
            throw new ArgumentException("A grant id is required.", nameof(grantId));
        }

        await using var cmd = dataSource.CreateCommand(_upsert);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = grantId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = detail.AsIssuer });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = detail.TokenEndpoint.AbsoluteUri });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = WriteList(detail.Resources) });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = WriteList(detail.Scopes) });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = detail.IncludeNickname });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = detail.IncludeRoles });
        cmd.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = _time.GetUtcNow().UtcDateTime, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string WriteList(IReadOnlyList<string> values)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string[] ReadList(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("A stored WAG list is not a JSON array.");
        }

        return [.. doc.RootElement.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new InvalidOperationException("A stored WAG list holds a non-string."))];
    }
}
