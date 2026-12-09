using System.Collections.Immutable;
using Bazaar.Server.Components.Backup.Recovery;
using Npgsql;

namespace Bazaar.Server.OwnerRecovery.Postgres;

/// <summary>
/// <see cref="IRecoveryCaseStore"/> over <c>owner_recovery_case</c> and <c>owner_recovery_event</c>. Insert and update are single
/// transactions that write the case and its events together; an update is conditional on the revision.
/// </summary>
public sealed class PostgresRecoveryCaseStore(NpgsqlDataSource dataSource) : IRecoveryCaseStore
{
    private const string _columns =
        "case_id, state, policy_n, policy_k, policy_lock_hours, initiated_by, initiated_at, lock_ends_at, accepted_members, revision";

    /// <inheritdoc />
    public async Task<StoredRecoveryCase?> GetAsync(string caseId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM owner_recovery_case WHERE case_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
        return await ReadAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<StoredRecoveryCase?> GetOpenAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_columns} FROM owner_recovery_case WHERE state NOT IN ('Completed', 'Cancelled')");
        return await ReadAsync(cmd, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> TryInsertAsync(RecoveryCase created, IReadOnlyList<RecoveryAuditEvent> events, byte[] nonce, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(nonce);
        if (nonce.Length < 16)
        {
            throw new ArgumentException("The nonce needs at least 16 bytes.", nameof(nonce));
        }

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await using (var cmd = new NpgsqlCommand(
                "INSERT INTO owner_recovery_case (case_id, state, policy_n, policy_k, policy_lock_hours, initiated_by, initiated_at, lock_ends_at, accepted_members, nonce, revision) " +
                "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, 1)", conn, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = created.CaseId });
                cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = created.State.ToString() });
                cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = created.Policy.BackupOwnerCount });
                cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = created.Policy.Threshold });
                cmd.Parameters.Add(new NpgsqlParameter<double> { TypedValue = created.Policy.RecoveryTimeLock.TotalHours });
                cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = created.InitiatedBy });
                cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = created.InitiatedAt.ToUniversalTime() });
                cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = created.LockEndsAt?.ToUniversalTime() });
                cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. created.AcceptedMembers] });
                cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = nonce });
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await AppendEventsAsync(conn, tx, created.CaseId, events, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // Another case is open, or the id exists. The transaction rolls back on dispose.
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryUpdateAsync(RecoveryCase updated, long expectedRevision, IReadOnlyList<RecoveryAuditEvent> events, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(events);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            int rows;
            await using (var cmd = new NpgsqlCommand(
                "UPDATE owner_recovery_case SET state = $2, lock_ends_at = $3, accepted_members = $4, revision = revision + 1 " +
                "WHERE case_id = $1 AND revision = $5", conn, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = updated.CaseId });
                cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = updated.State.ToString() });
                cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = updated.LockEndsAt?.ToUniversalTime() });
                cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. updated.AcceptedMembers] });
                cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = expectedRevision });
                rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (rows != 1)
            {
                return false;
            }

            await AppendEventsAsync(conn, tx, updated.CaseId, events, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetNonceAsync(string caseId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        await using var cmd = dataSource.CreateCommand("SELECT nonce FROM owner_recovery_case WHERE case_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as byte[];
    }

    private static async Task AppendEventsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string caseId, IReadOnlyList<RecoveryAuditEvent> events, CancellationToken ct)
    {
        foreach (var e in events)
        {
            // The case row was just inserted or updated in this transaction, so it is locked and the next seq cannot race.
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO owner_recovery_event (case_id, seq, kind, payload) " +
                "SELECT $1::text, COALESCE(MAX(seq), 0) + 1, $2::text, $3::text FROM owner_recovery_event WHERE case_id = $1", conn, tx);
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = e.Kind });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = e.Payload });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<StoredRecoveryCase?> ReadAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var policy = QuorumPolicy.Create(r.GetInt32(2), r.GetInt32(3), TimeSpan.FromHours(r.GetDouble(4)));
        var c = RecoveryCase.Rehydrate(
            r.GetString(0),
            Enum.Parse<RecoveryState>(r.GetString(1)),
            policy,
            r.GetString(5),
            r.GetFieldValue<DateTimeOffset>(6),
            r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
            r.GetFieldValue<string[]>(8));
        return new StoredRecoveryCase(c, r.GetInt64(9));
    }
}
