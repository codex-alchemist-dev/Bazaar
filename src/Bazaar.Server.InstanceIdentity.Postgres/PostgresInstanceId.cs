using Bazaar.Server.InstanceIdentity;
using Npgsql;

namespace Bazaar.Server.InstanceIdentity.Postgres;

/// <summary>
/// SQL-first store for <c>privacy_settings.instance_id</c> over the shared <see cref="NpgsqlDataSource"/>. It writes the id and nothing
/// else: the other columns keep their defaults, and no personal value is ever stored here. The unique index on a constant expression
/// (<c>Sql/instance_identity/0001</c>) guarantees one row, so the insert is race-safe.
/// </summary>
public sealed class PostgresInstanceId(NpgsqlDataSource dataSource, TimeProvider? time = null) : IInstanceIdSource, IInstanceIdProvisioner
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<string?> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT instance_id FROM privacy_settings LIMIT 1");
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    /// <inheritdoc />
    public async Task<string> EnsureAsync(CancellationToken cancellationToken = default)
    {
        if (await GetAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 } existing)
            return existing;

        var candidate = Guid.CreateVersion7(_time.GetUtcNow()).ToString("D");
        await using (var insert = dataSource.CreateCommand("INSERT INTO privacy_settings (instance_id) VALUES ($1) ON CONFLICT DO NOTHING"))
        {
            insert.Parameters.AddWithValue(candidate);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Read back: when another process won the race, its id is the one stored.
        return await GetAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The instance id was not stored.");
    }
}
