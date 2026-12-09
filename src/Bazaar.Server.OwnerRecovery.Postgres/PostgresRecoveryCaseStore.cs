using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Components.Backup.Recovery;
using Npgsql;

namespace Bazaar.Server.OwnerRecovery.Postgres;

/// <summary>
/// <see cref="IRecoveryCaseStore"/> over <c>owner_recovery_case</c> and <c>owner_recovery_event</c>. Insert and update are single
/// transactions that write the case and its events together; an update is conditional on the revision. An event payload is sealed
/// (doc 63 section 9, class A): new rows hold ciphertext in <c>payload_ct</c> and leave <c>payload</c> NULL, and rows from before migration
/// owner_recovery_postgres/0002 keep a plain payload until the seal backfill runs. The events carry no hash or signature of their own.
/// </summary>
public sealed class PostgresRecoveryCaseStore(NpgsqlDataSource dataSource, IColumnSealer sealer) : IRecoveryCaseStore
{
    private const string _columns =
        "case_id, state, policy_n, policy_k, policy_lock_hours, initiated_by, initiated_at, lock_ends_at, accepted_members, revision";

    /// <summary>The seal context of an event payload (doc 63 section 9, class A): bound to the table, column and the event's (case, seq), so a value cannot be moved to another row.</summary>
    public static ColumnSealContext PayloadContext(string caseId, int seq) =>
        new("owner_recovery_event", "payload", caseId + ":" + seq.ToString(CultureInfo.InvariantCulture), "owner_recovery");

    /// <summary>
    /// How the privileged backfill seals payloads written before migration owner_recovery_postgres/0002. The table is append-only by privilege only
    /// (the runtime role has no UPDATE; there is no trigger), so the migrator role updates it directly and no allowlist entry is needed.
    /// </summary>
    public static CompositeColumnBackfillSpec PayloadBackfillSpec { get; } = new(
        "owner_recovery_event", ["case_id", "seq"], "payload", "payload_ct", "payload_nonce", "payload_key_id",
        [],
        (key, _) => PayloadContext(key[0], int.Parse(key[1], CultureInfo.InvariantCulture)));

    /// <summary>
    /// Reads the payloads of a case's events in order: opened when sealed, as stored when the row is from before the seal migration. A payload
    /// that cannot be opened (moved row, wrong key) throws; it is never skipped.
    /// </summary>
    public async Task<IReadOnlyList<RecoveryAuditEvent>> ReadEventsAsync(string caseId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        await using var cmd = dataSource.CreateCommand(
            "SELECT seq, kind, payload, payload_ct, payload_nonce, payload_key_id FROM owner_recovery_event WHERE case_id = $1 ORDER BY seq");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var events = new List<RecoveryAuditEvent>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string payload;
            if (reader.IsDBNull(3))
            {
                payload = reader.GetString(2);
            }
            else
            {
                var value = new SealedColumnValue(reader.GetFieldValue<byte[]>(3), reader.GetFieldValue<byte[]>(4), reader.GetGuid(5));
                payload = Encoding.UTF8.GetString(await sealer.OpenAsync(value, PayloadContext(caseId, reader.GetInt32(0)), ct).ConfigureAwait(false));
            }

            events.Add(new RecoveryAuditEvent(reader.GetString(1), payload));
        }

        return events;
    }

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

    private async Task AppendEventsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string caseId, IReadOnlyList<RecoveryAuditEvent> events, CancellationToken ct)
    {
        foreach (var e in events)
        {
            // The case row was just inserted or updated in this transaction, so it is locked and the next seq cannot race. The seq is read
            // first because it is part of the seal context.
            int seq;
            await using (var next = new NpgsqlCommand("SELECT COALESCE(MAX(seq), 0) + 1 FROM owner_recovery_event WHERE case_id = $1", conn, tx))
            {
                next.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
                seq = (int)(await next.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            }

            var sealedPayload = await sealer.SealAsync(Encoding.UTF8.GetBytes(e.Payload), PayloadContext(caseId, seq), ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO owner_recovery_event (case_id, seq, kind, payload, payload_ct, payload_nonce, payload_key_id) VALUES ($1, $2, $3, NULL, $4, $5, $6)", conn, tx);
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = caseId });
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = seq });
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = e.Kind });
            cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedPayload.Ciphertext.ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedPayload.Nonce.ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sealedPayload.KeyId });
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
