using Bazaar.Server.Components.Remote;
using Npgsql;

namespace Bazaar.Server.Remote.Postgres;

/// <summary>
/// <see cref="IRefreshCredentialStore"/> over the shared <see cref="NpgsqlDataSource"/>, SQL-first (docs/implementation-plan.md).
/// Tables come from <c>remote/0001_pairing_auth.sql</c>. Hash lookups use the unique index on
/// <c>refresh_credential.hash</c>. Rotation is one transaction, and the partial unique index allows only one live row per device.
/// </summary>
public sealed class PostgresRefreshCredentialStore(NpgsqlDataSource dataSource) : IRefreshCredentialStore, IDeviceSessionStore, IIdentityDirectoryStore
{
    private const string _listHumansSql = "SELECT id, display_name, role, status FROM human ORDER BY display_name, id";

    // Last activity is the newest refresh credential's issue time; a device with none yet falls back to its creation time.
    private const string _listDevicesSql = """
        SELECT d.id, d.human_id, d.label, d.class, d.revision, d.revoked_at,
               COALESCE((SELECT max(rc.issued_at) FROM refresh_credential rc WHERE rc.device_id = d.id), d.created_at)
        FROM device d
        ORDER BY d.label, d.id
        """;

    private const string _findCredentialSql = """
        SELECT rc.id, rc.device_id, rc.issued_at, rc.retired_at, rc.expires_at,
               COALESCE(
                   (SELECT d.chain_started_at FROM device d WHERE d.id = rc.device_id),
                   (SELECT min(oldest.issued_at) FROM refresh_credential oldest WHERE oldest.device_id = rc.device_id))
        FROM refresh_credential rc
        WHERE rc.hash = $1
        """;

    private const string _findDeviceSql = "SELECT id, human_id, label, class, revision, revoked_at FROM device WHERE id = $1";

    private const string _findHumanSql = "SELECT id, display_name, role, status FROM human WHERE id = $1";

    private const string _insertDeviceSql =
        "INSERT INTO device (id, human_id, label, class, revision, created_at) VALUES ($1, $2, $3, $4, $5, $6)";

    private const string _insertCredentialSql =
        "INSERT INTO refresh_credential (id, device_id, hash, issued_at, expires_at) VALUES ($1, $2, $3, $4, $5)";

    // The retire statement also requires the device to be unrevoked, so a revocation that wins the race blocks rotation.
    private const string _retireSql = """
        UPDATE refresh_credential SET retired_at = $3
        WHERE id = $1 AND device_id = $2 AND retired_at IS NULL
          AND EXISTS (SELECT 1 FROM device d WHERE d.id = $2 AND d.revoked_at IS NULL)
        """;

    private const string _revokeSql = "UPDATE device SET revoked_at = $2, revision = revision + 1 WHERE id = $1 AND revoked_at IS NULL";

    private const string _signOutSql =
        "UPDATE device SET revoked_at = $2, revoked_reason = 'signout', revision = revision + 1 WHERE id = $1 AND revoked_at IS NULL";

    // Locks the row so a concurrent revoke or resume waits; the resume decides on what it read under the lock.
    private const string _lockDeviceSql = "SELECT human_id, revoked_at, revoked_reason FROM device WHERE id = $1 FOR UPDATE";

    private const string _resumeDeviceSql = "UPDATE device SET revoked_at = NULL, revoked_reason = NULL, revision = revision + 1, chain_started_at = $2 WHERE id = $1";

    private const string _restartChainSql = "UPDATE device SET chain_started_at = $2 WHERE id = $1";

    private const string _retireLiveSql = "UPDATE refresh_credential SET retired_at = $2 WHERE device_id = $1 AND retired_at IS NULL";

    // Only an active non-owner can be suspended; only a suspended person can come back. A removed person is never touched.
    private const string _suspendSql = "UPDATE human SET status = 'suspended' WHERE id = $1 AND status = 'active' AND role <> 'owner'";

    private const string _revokeHumanDevicesSql =
        "UPDATE device SET revoked_at = $2, revision = revision + 1 WHERE human_id = $1 AND revoked_at IS NULL RETURNING id";

    private const string _revokeHumanApprovalKeysSql = "UPDATE approval_key SET revoked_at = $2 WHERE human_id = $1 AND revoked_at IS NULL";

    private const string _unsuspendSql = "UPDATE human SET status = 'active' WHERE id = $1 AND status = 'suspended'";

    public async Task<IReadOnlyList<HumanRecord>> ListHumansAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_listHumansSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<HumanRecord>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            rows.Add(new HumanRecord(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        return rows;
    }

    public async Task<IReadOnlyList<DeviceDirectoryEntry>> ListDevicesAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_listDevicesSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<DeviceDirectoryEntry>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var device = new DeviceRecord(
                Id: reader.GetGuid(0),
                HumanId: reader.GetGuid(1),
                Label: reader.GetString(2),
                Class: reader.GetString(3),
                Revision: reader.GetInt32(4),
                RevokedAt: reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5));
            rows.Add(new DeviceDirectoryEntry(device, reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return rows;
    }

    public async Task<RefreshCredentialRecord?> FindByHashAsync(byte[] hash, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hash);
        await using var cmd = dataSource.CreateCommand(_findCredentialSql);
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = hash });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new RefreshCredentialRecord(
            Id: reader.GetGuid(0),
            DeviceId: reader.GetGuid(1),
            IssuedAt: reader.GetFieldValue<DateTimeOffset>(2),
            RetiredAt: reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
            ExpiresAt: reader.GetFieldValue<DateTimeOffset>(4),
            ChainStartedAt: reader.GetFieldValue<DateTimeOffset>(5));
    }

    public async Task<DeviceRecord?> FindDeviceAsync(Guid deviceId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_findDeviceSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new DeviceRecord(
            Id: reader.GetGuid(0),
            HumanId: reader.GetGuid(1),
            Label: reader.GetString(2),
            Class: reader.GetString(3),
            Revision: reader.GetInt32(4),
            RevokedAt: reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5));
    }

    public async Task<HumanRecord?> FindHumanAsync(Guid humanId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_findHumanSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = humanId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new HumanRecord(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
    }

    public async Task CreateDeviceAsync(
        DeviceRecord device,
        Guid credentialId,
        byte[] hash,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(hash);
        if (device.RevokedAt is not null)
            throw new ArgumentException("A new device cannot be revoked.", nameof(device));

        try
        {
            await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using (var insertDevice = new NpgsqlCommand(_insertDeviceSql, conn, tx))
            {
                insertDevice.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = device.Id });
                insertDevice.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = device.HumanId });
                insertDevice.Parameters.Add(new NpgsqlParameter<string> { TypedValue = device.Label });
                insertDevice.Parameters.Add(new NpgsqlParameter<string> { TypedValue = device.Class });
                insertDevice.Parameters.Add(new NpgsqlParameter<int> { TypedValue = device.Revision });
                insertDevice.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = issuedAt });
                await insertDevice.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await InsertCredentialAsync(conn, tx, credentialId, device.Id, hash, issuedAt, expiresAt, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // A concurrent issue for the same device won the insert. The store reports it as the same InvalidOperationException the
            // in-memory store throws, so the token service needs no database types.
            throw new InvalidOperationException("The device already exists.", ex);
        }
    }

    public async Task<bool> TryRotateAsync(
        Guid deviceId,
        Guid currentCredentialId,
        Guid nextCredentialId,
        byte[] nextHash,
        DateTimeOffset now,
        DateTimeOffset nextExpiresAt,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(nextHash);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        int retired;
        await using (var retire = new NpgsqlCommand(_retireSql, conn, tx))
        {
            retire.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = currentCredentialId });
            retire.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
            retire.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            retired = await retire.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Nothing was retired: already rotated, or the device is revoked. The transaction is disposed without a commit.
        if (retired == 0)
            return false;

        await InsertCredentialAsync(conn, tx, nextCredentialId, deviceId, nextHash, now, nextExpiresAt, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> RevokeDeviceAsync(Guid deviceId, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_revokeSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> SignOutDeviceAsync(Guid deviceId, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_signOutSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<DeviceResumeOutcome> TryResumeDeviceAsync(
        Guid deviceId,
        Guid humanId,
        Guid credentialId,
        byte[] hash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hash);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        bool wasRevoked;
        await using (var locked = new NpgsqlCommand(_lockDeviceSql, conn, tx))
        {
            locked.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
            await using var reader = await locked.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false) || reader.GetGuid(0) != humanId)
                return DeviceResumeOutcome.NotResumable;
            wasRevoked = !reader.IsDBNull(1);
            if (wasRevoked && (reader.IsDBNull(2) || reader.GetString(2) != "signout"))
                return DeviceResumeOutcome.NotResumable;
        }

        await using (var retire = new NpgsqlCommand(_retireLiveSql, conn, tx))
        {
            retire.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
            retire.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            await retire.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var resume = new NpgsqlCommand(wasRevoked ? _resumeDeviceSql : _restartChainSql, conn, tx))
        {
            resume.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
            resume.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            await resume.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await InsertCredentialAsync(conn, tx, credentialId, deviceId, hash, now, expiresAt, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return wasRevoked ? DeviceResumeOutcome.ResumedAfterSignOut : DeviceResumeOutcome.Resumed;
    }

    public async Task<SuspendResult> SuspendHumanAsync(Guid humanId, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var suspend = new NpgsqlCommand(_suspendSql, conn, tx))
        {
            suspend.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = humanId });
            if (await suspend.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
                return new SuspendResult(false, []);
        }

        var revoked = new List<Guid>();
        await using (var devices = new NpgsqlCommand(_revokeHumanDevicesSql, conn, tx))
        {
            devices.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = humanId });
            devices.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            await using var reader = await devices.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                revoked.Add(reader.GetGuid(0));
        }

        await using (var keys = new NpgsqlCommand(_revokeHumanApprovalKeysSql, conn, tx))
        {
            keys.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = humanId });
            keys.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            await keys.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new SuspendResult(true, revoked);
    }

    public async Task<bool> UnsuspendHumanAsync(Guid humanId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(_unsuspendSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = humanId });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    private static async Task InsertCredentialAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid credentialId,
        Guid deviceId,
        byte[] hash,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        CancellationToken ct)
    {
        await using var insert = new NpgsqlCommand(_insertCredentialSql, conn, tx);
        insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = credentialId });
        insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = deviceId });
        insert.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = hash });
        insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = issuedAt });
        insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = expiresAt });
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
