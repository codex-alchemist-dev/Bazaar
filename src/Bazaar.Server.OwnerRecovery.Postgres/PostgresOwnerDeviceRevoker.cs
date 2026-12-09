using Npgsql;

namespace Bazaar.Server.OwnerRecovery.Postgres;

/// <summary>
/// <see cref="IOwnerDeviceRevoker"/>: in one transaction marks every live device, approval key, biometric credential and passkey of the
/// owner human revoked and retires their refresh credentials (doc 48 section 7: the old keys are revoked). Rows are kept, never deleted.
/// </summary>
public sealed class PostgresOwnerDeviceRevoker(NpgsqlDataSource dataSource) : IOwnerDeviceRevoker
{
    /// <inheritdoc />
    public async Task<int> RevokeAllAsync(Guid ownerHumanId, string reason, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Refresh secrets first: they hang off the devices, which are still identified by human_id.
        await RunAsync(conn, tx, ownerHumanId,
            "UPDATE refresh_credential SET retired_at = now() WHERE retired_at IS NULL " +
            "AND device_id IN (SELECT id FROM device WHERE human_id = $1)", ct).ConfigureAwait(false);
        await RunAsync(conn, tx, ownerHumanId, "UPDATE approval_key SET revoked_at = now() WHERE human_id = $1 AND revoked_at IS NULL", ct).ConfigureAwait(false);
        await RunAsync(conn, tx, ownerHumanId, "UPDATE biometric_credential SET revoked_at = now() WHERE human_id = $1 AND revoked_at IS NULL", ct).ConfigureAwait(false);
        await RunAsync(conn, tx, ownerHumanId, "UPDATE passkey_credential SET revoked_at = now() WHERE human_id = $1 AND revoked_at IS NULL", ct).ConfigureAwait(false);
        var devices = await RunAsync(conn, tx, ownerHumanId, "UPDATE device SET revoked_at = now() WHERE human_id = $1 AND revoked_at IS NULL", ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return devices;
    }

    private static async Task<int> RunAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid humanId, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = humanId });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
