using Bazaar.Server.Components.Backup.Recovery;
using Npgsql;

namespace Bazaar.Server.OwnerRecovery.Postgres;

/// <summary>
/// <see cref="IRecoveryMemberStore"/> over <c>owner_recovery_member</c> and the single-row <c>owner_recovery_quorum</c>. The sign count
/// advance is one conditional UPDATE, and saving the quorum replaces the row and drops credentials of removed members in one transaction.
/// </summary>
public sealed class PostgresRecoveryMemberStore(NpgsqlDataSource dataSource) : IRecoveryMemberStore
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListMemberIdsAsync(CancellationToken ct = default)
    {
        // Registered means holding a credential (members are registered before any quorum exists) or named in the saved quorum.
        await using var cmd = dataSource.CreateCommand(
            "SELECT id FROM (SELECT DISTINCT id COLLATE \"C\" AS id FROM (SELECT member_id AS id FROM owner_recovery_member " +
            "UNION ALL SELECT unnest(member_ids) FROM owner_recovery_quorum) u) m ORDER BY id");
        var ids = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(r.GetString(0));
        }

        return ids;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Fido2Credential>> CredentialsAsync(string memberId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberId);
        await using var cmd = dataSource.CreateCommand(
            "SELECT credential_id, cose_key, sign_count FROM owner_recovery_member WHERE member_id = $1 ORDER BY credential_id");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = memberId });
        var list = new List<Fido2Credential>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new Fido2Credential(r.GetFieldValue<byte[]>(0), r.GetFieldValue<byte[]>(1), checked((uint)r.GetInt64(2))));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task AddCredentialAsync(string memberId, Fido2Credential credential, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberId);
        ArgumentNullException.ThrowIfNull(credential);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO owner_recovery_member (credential_id, member_id, cose_key, sign_count) VALUES ($1, $2, $3, $4) " +
            "ON CONFLICT (credential_id) DO NOTHING");
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = credential.CredentialId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = memberId });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = credential.CoseKey });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = credential.SignCount });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> AdvanceSignCountAsync(string memberId, byte[] credentialId, uint newSignCount, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberId);
        ArgumentNullException.ThrowIfNull(credentialId);
        await using var cmd = dataSource.CreateCommand(
            "UPDATE owner_recovery_member SET sign_count = $3 WHERE credential_id = $1 AND member_id = $2 AND sign_count < $3");
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = credentialId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = memberId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = newSignCount });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task SaveQuorumAsync(QuorumPolicy policy, IReadOnlyList<string> memberIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(memberIds);
        // Validate through the policy factory so a stored quorum can never be one the state machine would refuse.
        var valid = QuorumPolicy.Create(policy.BackupOwnerCount, policy.Threshold, policy.RecoveryTimeLock);
        if (memberIds.Count != valid.BackupOwnerCount
            || memberIds.Any(string.IsNullOrWhiteSpace)
            || memberIds.Distinct(StringComparer.Ordinal).Count() != memberIds.Count)
        {
            throw new ArgumentException($"The policy has {valid.BackupOwnerCount} backup owners; got {memberIds.Count} distinct non-empty ids.", nameof(memberIds));
        }

        string[] ids = [.. memberIds];
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO owner_recovery_quorum (singleton, n, k, lock_hours, member_ids) VALUES (true, $1, $2, $3, $4) " +
            "ON CONFLICT (singleton) DO UPDATE SET n = EXCLUDED.n, k = EXCLUDED.k, lock_hours = EXCLUDED.lock_hours, member_ids = EXCLUDED.member_ids",
            conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = valid.BackupOwnerCount });
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = valid.Threshold });
            cmd.Parameters.Add(new NpgsqlParameter<double> { TypedValue = valid.RecoveryTimeLock.TotalHours });
            cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = ids });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // A backup owner who left the set loses their credentials with it.
        await using (var cmd = new NpgsqlCommand("DELETE FROM owner_recovery_member WHERE NOT (member_id = ANY($1))", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = ids });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<QuorumPolicy?> GetQuorumAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT n, k, lock_hours FROM owner_recovery_quorum");
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false)
            ? QuorumPolicy.Create(r.GetInt32(0), r.GetInt32(1), TimeSpan.FromHours(r.GetDouble(2)))
            : null;
    }
}
