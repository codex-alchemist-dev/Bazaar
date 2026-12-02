using Cdax.Identity.Signing;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// Durable <see cref="Cdax.Identity.Signing.ISigningKeyStore"/> over <c>identity_asymmetric_key</c> (migration identity/0004). Holds the
/// private key only as sealed bytes (sealed by the host KEK sealer before they reach this class) and the public half for good.
/// </summary>
public sealed class PostgresAsymmetricKeyStore(NpgsqlDataSource dataSource) : Cdax.Identity.Signing.ISigningKeyStore
{
    private const string _columns = "purpose, version, algorithm, public_key, fingerprint, created_at, retired_at, sealed_private_key";

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(SealedSigningKey key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        var info = key.Info;
        await using var cmd = dataSource.CreateCommand(
            $"INSERT INTO identity_asymmetric_key ({_columns}) VALUES ($1, $2, $3, $4, $5, $6, $7, $8) ON CONFLICT (purpose, version) DO NOTHING");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = info.Purpose });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = info.Version });
        cmd.Parameters.Add(new NpgsqlParameter<short> { TypedValue = (short)info.Algorithm });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = info.PublicKey });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = info.Fingerprint });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = info.CreatedAt });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)info.RetiredAt ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = key.SealedPrivateKey });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SealedSigningKey>> ListAsync(string purpose, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM identity_asymmetric_key WHERE purpose = $1 ORDER BY version");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = purpose });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<SealedSigningKey>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var info = new SigningKeyInfo(
                reader.GetString(0),
                reader.GetInt32(1),
                (SigningAlgorithm)reader.GetInt16(2),
                reader.GetFieldValue<byte[]>(3),
                reader.GetString(4),
                reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6));
            rows.Add(new SealedSigningKey(info, reader.GetFieldValue<byte[]>(7)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task RetireAsync(string purpose, int version, DateTimeOffset at, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE identity_asymmetric_key SET retired_at = $3, sealed_private_key = '\\x'::bytea WHERE purpose = $1 AND version = $2");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = purpose });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = version });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = at });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string purpose, int version, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("DELETE FROM identity_asymmetric_key WHERE purpose = $1 AND version = $2");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = purpose });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = version });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
