using Cdax.Core;
using Npgsql;
using static Bazaar.Server.Reimport.Postgres.FieldJson;

namespace Bazaar.Server.Reimport.Postgres;

/// <summary>
/// The Postgres <see cref="IReimportSessionStore"/> over <c>reimport_session</c>, <c>reimport_conflict</c>, <c>reimport_pending_write</c> and
/// <c>reimport_rejected_field</c> (migrations <c>reimport/0002</c> to <c>0004</c>, doc 76 section 6.3). A session persists server side, so a closed
/// pane or client loses nothing. A session and its rejected fields commit together, and a pending-write list is replaced whole in one
/// transaction. Conflict rows are never deleted by this store.
/// </summary>
public sealed class PostgresReimportSessionStore(NpgsqlDataSource dataSource) : IReimportSessionStore
{
    private const string _upsertSession =
        "INSERT INTO reimport_session (session_id, snapshot_id, submitted_by, state, fields_applied, conflicts_total, conflicts_open, " +
        "source_sha256, created_at, expires_at, error) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11) " +
        "ON CONFLICT (session_id) DO UPDATE SET snapshot_id = EXCLUDED.snapshot_id, state = EXCLUDED.state, " +
        "fields_applied = EXCLUDED.fields_applied, conflicts_total = EXCLUDED.conflicts_total, conflicts_open = EXCLUDED.conflicts_open, " +
        "expires_at = EXCLUDED.expires_at, error = EXCLUDED.error";
    private const string _deleteRejected = "DELETE FROM reimport_rejected_field WHERE session_id = $1";
    private const string _insertRejected =
        "INSERT INTO reimport_rejected_field (session_id, target_kind, target_id, field, raw_value, reason) VALUES ($1, $2, $3, $4, $5, $6)";
    private const string _getSession =
        "SELECT snapshot_id, submitted_by, state, fields_applied, conflicts_total, conflicts_open, source_sha256, created_at, expires_at, error " +
        "FROM reimport_session WHERE session_id = $1";
    private const string _listOpenIds =
        "SELECT session_id FROM reimport_session WHERE submitted_by = $1 AND state IN ('diffed', 'awaiting_review') " +
        "ORDER BY created_at DESC, session_id";
    private const string _listRejected =
        "SELECT target_kind, target_id, field, raw_value, reason FROM reimport_rejected_field WHERE session_id = $1 " +
        "ORDER BY target_kind COLLATE \"C\", target_id COLLATE \"C\", field COLLATE \"C\"";
    private const string _upsertConflict =
        "INSERT INTO reimport_conflict (conflict_id, session_id, target_kind, target_id, field, base_value, ours_value, theirs_value, group_key, " +
        "state, choice, manual_value, decided_by, on_behalf_of, decided_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15) " +
        "ON CONFLICT (conflict_id) DO UPDATE SET ours_value = EXCLUDED.ours_value, group_key = EXCLUDED.group_key, state = EXCLUDED.state, " +
        "choice = EXCLUDED.choice, manual_value = EXCLUDED.manual_value, decided_by = EXCLUDED.decided_by, " +
        "on_behalf_of = EXCLUDED.on_behalf_of, decided_at = EXCLUDED.decided_at";
    private const string _conflictColumns =
        "conflict_id, session_id, target_kind, target_id, field, base_value, ours_value, theirs_value, group_key, state, choice, manual_value, " +
        "decided_by, on_behalf_of, decided_at";
    private const string _listConflicts =
        "SELECT " + _conflictColumns + " FROM reimport_conflict WHERE session_id = $1 " +
        "ORDER BY target_kind COLLATE \"C\", target_id COLLATE \"C\", field COLLATE \"C\"";
    private const string _getConflict = "SELECT " + _conflictColumns + " FROM reimport_conflict WHERE conflict_id = $1";
    private const string _deletePending = "DELETE FROM reimport_pending_write WHERE session_id = $1";
    private const string _insertPending =
        "INSERT INTO reimport_pending_write (session_id, target_kind, target_id, fields, applied) VALUES ($1, $2, $3, $4::jsonb, $5)";
    private const string _listPending =
        "SELECT target_kind, target_id, fields::text, applied FROM reimport_pending_write WHERE session_id = $1 " +
        "ORDER BY target_kind COLLATE \"C\", target_id COLLATE \"C\"";

    /// <inheritdoc />
    public async ValueTask SaveSessionAsync(ReimportSession session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(_upsertSession, conn, tx))
        {
            cmd.Parameters.Add(P(session.SessionId));
            cmd.Parameters.Add(P<Guid?>(session.SnapshotId));
            cmd.Parameters.Add(P(session.SubmittedBy.ToString()));
            cmd.Parameters.Add(P(StateName(session.State)));
            cmd.Parameters.Add(P(session.FieldsApplied));
            cmd.Parameters.Add(P(session.ConflictsTotal));
            cmd.Parameters.Add(P(session.ConflictsOpen));
            cmd.Parameters.Add(P(session.SourceSha256));
            cmd.Parameters.Add(P(session.CreatedAt));
            cmd.Parameters.Add(P(session.ExpiresAt));
            cmd.Parameters.Add(P<string?>(session.Error));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var cmd = new NpgsqlCommand(_deleteRejected, conn, tx))
        {
            cmd.Parameters.Add(P(session.SessionId));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var rejected in session.Rejected)
        {
            await using var cmd = new NpgsqlCommand(_insertRejected, conn, tx);
            cmd.Parameters.Add(P(session.SessionId));
            cmd.Parameters.Add(P(rejected.TargetKind));
            cmd.Parameters.Add(P(rejected.TargetId));
            cmd.Parameters.Add(P(rejected.Field));
            cmd.Parameters.Add(P<string?>(rejected.Value));
            cmd.Parameters.Add(P(rejected.Reason));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<ReimportSession?> GetSessionAsync(Guid sessionId, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        ReimportSession session;
        await using (var cmd = new NpgsqlCommand(_getSession, conn))
        {
            cmd.Parameters.Add(P(sessionId));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            session = new ReimportSession(
                sessionId,
                reader.IsDBNull(0) ? null : reader.GetGuid(0),
                Principal.Parse(reader.GetString(1)),
                ParseState(reader.GetString(2)),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetString(6),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.GetFieldValue<DateTimeOffset>(8))
            {
                Error = reader.IsDBNull(9) ? null : reader.GetString(9),
            };
        }

        var rejected = new List<RejectedField>();
        await using (var cmd = new NpgsqlCommand(_listRejected, conn))
        {
            cmd.Parameters.Add(P(sessionId));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rejected.Add(new RejectedField(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4)));
            }
        }

        return session with { Rejected = rejected };
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ReimportSession>> ListOpenAsync(Principal submittedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(submittedBy);
        var ids = new List<Guid>();
        await using (var cmd = dataSource.CreateCommand(_listOpenIds))
        {
            cmd.Parameters.Add(P(submittedBy.ToString()));
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        var sessions = new List<ReimportSession>(ids.Count);
        foreach (var id in ids)
        {
            if (await GetSessionAsync(id, ct).ConfigureAwait(false) is { } session)
            {
                sessions.Add(session);
            }
        }

        return sessions;
    }

    /// <inheritdoc />
    public async ValueTask SaveConflictsAsync(IReadOnlyList<ReimportConflict> conflicts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        if (conflicts.Count == 0)
        {
            return;
        }

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var batch = new NpgsqlBatch(conn, tx))
        {
            foreach (var c in conflicts)
            {
                var command = new NpgsqlBatchCommand(_upsertConflict);
                command.Parameters.Add(P(c.ConflictId));
                command.Parameters.Add(P(c.SessionId));
                command.Parameters.Add(P(c.TargetKind));
                command.Parameters.Add(P(c.TargetId));
                command.Parameters.Add(P(c.Field));
                command.Parameters.Add(P<string?>(c.Base));
                command.Parameters.Add(P<string?>(c.Ours));
                command.Parameters.Add(P<string?>(c.Theirs));
                command.Parameters.Add(P<string?>(c.GroupKey));
                command.Parameters.Add(P(ConflictStateName(c.State)));
                command.Parameters.Add(P<string?>(c.Choice is { } choice ? ChoiceName(choice) : null));
                command.Parameters.Add(P<string?>(c.ManualValue));
                command.Parameters.Add(P<string?>(c.DecidedBy?.ToString()));
                command.Parameters.Add(P<string?>(c.OnBehalfOf?.ToString()));
                command.Parameters.Add(P(c.DecidedAt));
                batch.BatchCommands.Add(command);
            }

            await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ReimportConflict>> ListConflictsAsync(Guid sessionId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_listConflicts);
        cmd.Parameters.Add(P(sessionId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<ReimportConflict>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(ReadConflict(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask<ReimportConflict?> GetConflictAsync(Guid conflictId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_getConflict);
        cmd.Parameters.Add(P(conflictId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadConflict(reader) : null;
    }

    /// <inheritdoc />
    public async ValueTask SavePendingAsync(Guid sessionId, IReadOnlyList<PendingWrite> pending, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pending);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(_deletePending, conn, tx))
        {
            cmd.Parameters.Add(P(sessionId));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var write in pending)
        {
            await using var cmd = new NpgsqlCommand(_insertPending, conn, tx);
            cmd.Parameters.Add(P(sessionId));
            cmd.Parameters.Add(P(write.TargetKind));
            cmd.Parameters.Add(P(write.TargetId));
            cmd.Parameters.Add(P(Write(write.Fields)));
            cmd.Parameters.Add(P(write.Applied));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PendingWrite>> ListPendingAsync(Guid sessionId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_listPending);
        cmd.Parameters.Add(P(sessionId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<PendingWrite>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new PendingWrite(reader.GetString(0), reader.GetString(1), Read(reader.GetString(2)), reader.GetBoolean(3)));
        }

        return list;
    }

    private static ReimportConflict ReadConflict(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4),
        r.IsDBNull(5) ? null : r.GetString(5),
        r.IsDBNull(6) ? null : r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        r.IsDBNull(8) ? null : r.GetString(8),
        ParseConflictState(r.GetString(9)),
        r.IsDBNull(10) ? null : ParseChoice(r.GetString(10)),
        r.IsDBNull(11) ? null : r.GetString(11),
        r.IsDBNull(12) ? null : Principal.Parse(r.GetString(12)),
        r.IsDBNull(13) ? null : Principal.Parse(r.GetString(13)),
        r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14));

    /// <summary>The stored name of a session state. The CHECK on <c>reimport_session.state</c> lists exactly these.</summary>
    internal static string StateName(ReimportSessionState state) => state switch
    {
        ReimportSessionState.Scanning => "scanning",
        ReimportSessionState.Diffed => "diffed",
        ReimportSessionState.AwaitingReview => "awaiting_review",
        ReimportSessionState.Committing => "committing",
        ReimportSessionState.Complete => "complete",
        ReimportSessionState.Abandoned => "abandoned",
        ReimportSessionState.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "No stored name for this session state."),
    };

    private static ReimportSessionState ParseState(string name) => name switch
    {
        "scanning" => ReimportSessionState.Scanning,
        "diffed" => ReimportSessionState.Diffed,
        "awaiting_review" => ReimportSessionState.AwaitingReview,
        "committing" => ReimportSessionState.Committing,
        "complete" => ReimportSessionState.Complete,
        "abandoned" => ReimportSessionState.Abandoned,
        "failed" => ReimportSessionState.Failed,
        _ => throw new InvalidDataException("Unknown reimport session state '" + name + "'."),
    };

    /// <summary>The stored name of a conflict state. The CHECK on <c>reimport_conflict.state</c> lists exactly these.</summary>
    internal static string ConflictStateName(ConflictState state) => state switch
    {
        ConflictState.Open => "open",
        ConflictState.Resolved => "resolved",
        ConflictState.Stale => "stale",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "No stored name for this conflict state."),
    };

    private static ConflictState ParseConflictState(string name) => name switch
    {
        "open" => ConflictState.Open,
        "resolved" => ConflictState.Resolved,
        "stale" => ConflictState.Stale,
        _ => throw new InvalidDataException("Unknown reimport conflict state '" + name + "'."),
    };

    private static string ChoiceName(ConflictChoice choice) => choice switch
    {
        ConflictChoice.TakeTheirs => "take_theirs",
        ConflictChoice.KeepOurs => "keep_ours",
        ConflictChoice.ManualValue => "manual_value",
        _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, "No stored name for this choice."),
    };

    private static ConflictChoice ParseChoice(string name) => name switch
    {
        "take_theirs" => ConflictChoice.TakeTheirs,
        "keep_ours" => ConflictChoice.KeepOurs,
        "manual_value" => ConflictChoice.ManualValue,
        _ => throw new InvalidDataException("Unknown reimport conflict choice '" + name + "'."),
    };
}
