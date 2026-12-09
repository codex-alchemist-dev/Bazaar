using Bazaar.Secrets;
using Bazaar.Server.CredentialBroker.Rotation;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// <see cref="IScopeSecretSampleSource"/> over the secret store's <c>secret_record</c> table: one stored (still sealed) version per scope, the
/// first by name. It reads ciphertext only and never opens it; the rotation class opens it under the new wrap in its test call. A narrow
/// read-only query, so the secret store's repository contract stays unchanged.
/// </summary>
public sealed class PostgresScopeSecretSampleSource(NpgsqlDataSource dataSource) : IScopeSecretSampleSource
{
    private const string _sql =
        "SELECT scope_key, name, version, nonce, ciphertext, tag, updated_at FROM secret_record WHERE scope_key = $1 ORDER BY name LIMIT 1";

    /// <inheritdoc />
    public async Task<SecretRecord?> GetSampleAsync(string scopeKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = scopeKey });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SecretRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetFieldValue<byte[]>(3),
            reader.GetFieldValue<byte[]>(4),
            reader.GetFieldValue<byte[]>(5),
            reader.GetFieldValue<DateTimeOffset>(6));
    }
}
