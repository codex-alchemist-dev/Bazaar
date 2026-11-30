using Bazaar.Server.VmGuestNonce;
using Npgsql;

namespace Bazaar.Server.VmGuestNonce.Postgres;

/// <summary>
/// SQL-first access to <c>vm_guest_nonce</c> (this module's migration vm_guest_nonce/0001). Only the SHA-256 hash of a nonce is stored,
/// never the value. Every statement is parameterised. The consume step is one UPDATE, so two guests presenting the same nonce cannot both win.
/// </summary>
public sealed class PostgresGuestNonceStore(NpgsqlDataSource dataSource) : IGuestNonceStore
{
    // One row per VM: a new issue replaces the old row and clears consumed_at.
    private const string _upsertSql = """
        INSERT INTO vm_guest_nonce (vm_id, hash, issued_at, expires_at, consumed_at)
        VALUES (@vm_id, @hash, @issued_at, @expires_at, NULL)
        ON CONFLICT (vm_id) DO UPDATE
        SET hash = EXCLUDED.hash,
            issued_at = EXCLUDED.issued_at,
            expires_at = EXCLUDED.expires_at,
            consumed_at = NULL
        """;

    private const string _tryConsumeSql = """
        UPDATE vm_guest_nonce
        SET consumed_at = @now
        WHERE vm_id = @vm_id
          AND consumed_at IS NULL
          AND expires_at > @now
          AND hash = @hash
        """;

    private const string _hasPendingSql = """
        SELECT EXISTS (
            SELECT 1 FROM vm_guest_nonce
            WHERE vm_id = @vm_id AND consumed_at IS NULL AND expires_at > @now)
        """;

    private const string _deleteSql = "DELETE FROM vm_guest_nonce WHERE vm_id = @vm_id";

    /// <inheritdoc />
    public async ValueTask UpsertAsync(GuestNonceRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var cmd = dataSource.CreateCommand(_upsertSql);
        cmd.Parameters.AddWithValue("vm_id", record.VmId);
        cmd.Parameters.AddWithValue("hash", record.Hash);
        cmd.Parameters.AddWithValue("issued_at", record.IssuedAt);
        cmd.Parameters.AddWithValue("expires_at", record.ExpiresAt);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryConsumeAsync(Guid vmId, byte[] hash, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hash);
        await using var cmd = dataSource.CreateCommand(_tryConsumeSql);
        cmd.Parameters.AddWithValue("vm_id", vmId);
        cmd.Parameters.AddWithValue("hash", hash);
        cmd.Parameters.AddWithValue("now", now);
        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return affected == 1;
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasPendingAsync(Guid vmId, DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_hasPendingSql);
        cmd.Parameters.AddWithValue("vm_id", vmId);
        cmd.Parameters.AddWithValue("now", now);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is true;
    }

    /// <inheritdoc />
    public async ValueTask DeleteAsync(Guid vmId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_deleteSql);
        cmd.Parameters.AddWithValue("vm_id", vmId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
