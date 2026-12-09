using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>Durable <see cref="IRotationStateStore"/> over <c>broker_rotation_state</c>. Errors throw, so a rotation never runs on a guess.</summary>
public sealed class PostgresRotationStateStore(NpgsqlDataSource dataSource) : IRotationStateStore
{
    private const string _get = "SELECT last_rotated_at FROM broker_rotation_state WHERE secret_class = $1";
    private const string _set =
        "INSERT INTO broker_rotation_state (secret_class, last_rotated_at) VALUES ($1, $2) " +
        "ON CONFLICT (secret_class) DO UPDATE SET last_rotated_at = EXCLUDED.last_rotated_at";

    /// <inheritdoc />
    public async Task<DateTimeOffset?> GetLastRotatedAsync(string secretClass, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretClass);
        await using var cmd = dataSource.CreateCommand(_get);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = secretClass });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? reader.GetFieldValue<DateTimeOffset>(0) : null;
    }

    /// <inheritdoc />
    public async Task SetLastRotatedAsync(string secretClass, DateTimeOffset at, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretClass);
        await using var cmd = dataSource.CreateCommand(_set);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = secretClass });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = at.ToUniversalTime() });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
