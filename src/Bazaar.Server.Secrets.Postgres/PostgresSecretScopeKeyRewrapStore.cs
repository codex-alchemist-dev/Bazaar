using Bazaar.Secrets;
using Bazaar.Server.Identity.Kek;
using Npgsql;

namespace Bazaar.Server.Secrets.Postgres;

/// <summary>
/// The secret store's scope data keys (<c>secret_scope_key</c>) as a re-wrap target (doc 14: a KEK provider switch is one re-wrap for
/// every key the host KEK wraps). A destroyed scope has no wrap and is skipped. The associated data names the scope and the KEK id, so
/// moving a wrap to a new KEK also changes its associated data; <see cref="KekRewriter"/> handles that through
/// <see cref="KekKeyedWrapRecord.AssociatedDataFor"/>.
/// </summary>
public sealed class PostgresSecretScopeKeyRewrapStore(NpgsqlDataSource dataSource) : IKekKeyedRewrapStore
{
    private const string _listSql = """
        SELECT scope_key, kek_id, wrapped_key FROM secret_scope_key
        WHERE destroyed_at IS NULL AND wrapped_key IS NOT NULL AND ($1::text IS NULL OR scope_key > $1)
        ORDER BY scope_key
        LIMIT $2
        """;

    private const string _replaceSql = """
        UPDATE secret_scope_key SET wrapped_key = $3, kek_id = $4
        WHERE scope_key = $1 AND wrapped_key = $2 AND destroyed_at IS NULL
        """;

    /// <inheritdoc />
    public async Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(_listSql);
        command.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = afterKey, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });

        var rows = new List<KekKeyedWrapRecord>(limit);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var scopeKey = reader.GetString(0);
            rows.Add(new KekKeyedWrapRecord(scopeKey, reader.GetString(1), reader.GetFieldValue<byte[]>(2), kekId => SecretScopeKeyAad.For(scopeKey, kekId)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(kekId);
        await using var command = dataSource.CreateCommand(_replaceSql);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        command.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = expected.ToArray(), NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea });
        command.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = replacement.ToArray(), NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bytea });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = kekId });

        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }
}
