using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Alerts.Postgres;

/// <summary>
/// SQL-first alert store over <c>alert</c> and <c>alert_event</c> (docs/design/96 section 5). A save is one transaction: upsert the
/// alert, append the event. The partial unique index on live fingerprints is the backstop for idempotent publish; its violation becomes
/// an <see cref="AlertConflictException"/> so the caller folds into the other writer's alert.
/// </summary>
public sealed class PostgresAlertStore(NpgsqlDataSource dataSource) : IAlertStore
{
    private const string _uniqueViolation = "23505";

    private const string _columns =
        "alert_id, producer, kind, fingerprint, tier_key, state, subject_ref, payload_ids, source_trust, owning_role, subject_owner_id, "
        + "opened_at, expires_at, ack_by, ack_at, resolved_at, snoozed_until, next_reminder_at, reminder_count, last_raised_at";

    private const string _upsertSql = """
        INSERT INTO alert (alert_id, producer, kind, fingerprint, tier_key, state, subject_ref, payload_ids, source_trust, owning_role, subject_owner_id,
            opened_at, expires_at, ack_by, ack_at, resolved_at, snoozed_until, next_reminder_at, reminder_count, last_raised_at)
        VALUES (@alert_id, @producer, @kind, @fingerprint, @tier_key, @state, @subject_ref, @payload_ids, @source_trust, @owning_role, @subject_owner_id,
            @opened_at, @expires_at, @ack_by, @ack_at, @resolved_at, @snoozed_until, @next_reminder_at, @reminder_count, @last_raised_at)
        ON CONFLICT (alert_id) DO UPDATE SET
            tier_key = EXCLUDED.tier_key, state = EXCLUDED.state, payload_ids = EXCLUDED.payload_ids, source_trust = EXCLUDED.source_trust,
            expires_at = EXCLUDED.expires_at, ack_by = EXCLUDED.ack_by, ack_at = EXCLUDED.ack_at, resolved_at = EXCLUDED.resolved_at,
            snoozed_until = EXCLUDED.snoozed_until, next_reminder_at = EXCLUDED.next_reminder_at, reminder_count = EXCLUDED.reminder_count,
            last_raised_at = EXCLUDED.last_raised_at
        """;

    private const string _eventSql = """
        INSERT INTO alert_event (alert_id, kind, actor_kind, actor_id, at, detail)
        VALUES (@alert_id, @kind, @actor_kind, @actor_id, @at, @detail)
        """;

    public async ValueTask<AlertRecord?> FindOpenByFingerprintAsync(string fingerprint, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM alert WHERE fingerprint = @fp AND state IN ('open', 'acknowledged', 'snoozed')");
        cmd.Parameters.AddWithValue("fp", fingerprint);
        return await ReadOneAsync(cmd, ct).ConfigureAwait(false);
    }

    public async ValueTask<AlertRecord?> GetAsync(Guid alertId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM alert WHERE alert_id = @id");
        cmd.Parameters.AddWithValue("id", alertId);
        return await ReadOneAsync(cmd, ct).ConfigureAwait(false);
    }

    public async ValueTask SaveAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        ArgumentNullException.ThrowIfNull(change);
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await using (var cmd = new NpgsqlCommand(_upsertSql, conn, tx))
            {
                Bind(cmd, alert);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using (var ev = new NpgsqlCommand(_eventSql, conn, tx))
            {
                ev.Parameters.AddWithValue("alert_id", change.AlertId);
                ev.Parameters.AddWithValue("kind", change.Kind);
                ev.Parameters.AddWithValue("actor_kind", change.ActorKind.ToString().ToLowerInvariant());
                ev.Parameters.AddWithValue("actor_id", change.ActorId);
                ev.Parameters.AddWithValue("at", change.At);
                ev.Parameters.AddWithValue("detail", (object?)change.Detail ?? DBNull.Value);
                await ev.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == _uniqueViolation && ex.ConstraintName == "alert_live_fingerprint_idx")
        {
            throw new AlertConflictException(alert.Fingerprint);
        }
    }

    public async ValueTask<IReadOnlyList<AlertRecord>> ListLiveAsync(int limit, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand($"SELECT {_columns} FROM alert WHERE state IN ('open', 'acknowledged', 'snoozed') ORDER BY opened_at, alert_id LIMIT @limit");
        cmd.Parameters.AddWithValue("limit", limit);
        var list = new List<AlertRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(Read(r));
        }

        return list;
    }

    public async ValueTask<IReadOnlyList<AlertEvent>> ListEventsAsync(Guid alertId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT alert_id, kind, actor_kind, actor_id, at, detail FROM alert_event WHERE alert_id = @id ORDER BY seq");
        cmd.Parameters.AddWithValue("id", alertId);
        var list = new List<AlertEvent>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new AlertEvent(r.GetGuid(0), r.GetString(1), Enum.Parse<AlertActorKind>(r.GetString(2), ignoreCase: true), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetString(5)));
        }

        return list;
    }

    private static async ValueTask<AlertRecord?> ReadOneAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    private static void Bind(NpgsqlCommand cmd, AlertRecord a)
    {
        var p = cmd.Parameters;
        p.AddWithValue("alert_id", a.AlertId);
        p.AddWithValue("producer", a.Producer);
        p.AddWithValue("kind", a.Kind);
        p.AddWithValue("fingerprint", a.Fingerprint);
        p.AddWithValue("tier_key", a.TierKey);
        p.AddWithValue("state", a.State.ToString().ToLowerInvariant());
        p.AddWithValue("subject_ref", a.SubjectRef);
        p.Add(new NpgsqlParameter("payload_ids", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(a.PayloadIds.ToDictionary(k => k.Key, k => k.Value), AlertJson.Default.DictionaryStringString) });
        p.AddWithValue("source_trust", a.SourceTrust.ToString().ToLowerInvariant());
        p.AddWithValue("owning_role", a.OwningRole);
        p.AddWithValue("subject_owner_id", (object?)a.SubjectOwnerId ?? DBNull.Value);
        p.AddWithValue("opened_at", a.OpenedAt);
        p.AddWithValue("expires_at", (object?)a.ExpiresAt ?? DBNull.Value);
        p.AddWithValue("ack_by", (object?)a.AckBy ?? DBNull.Value);
        p.AddWithValue("ack_at", (object?)a.AckAt ?? DBNull.Value);
        p.AddWithValue("resolved_at", (object?)a.ResolvedAt ?? DBNull.Value);
        p.AddWithValue("snoozed_until", (object?)a.SnoozedUntil ?? DBNull.Value);
        p.AddWithValue("next_reminder_at", (object?)a.NextReminderAt ?? DBNull.Value);
        p.AddWithValue("reminder_count", a.ReminderCount);
        p.AddWithValue("last_raised_at", a.LastRaisedAt);
    }

    private static AlertRecord Read(NpgsqlDataReader r)
    {
        DateTimeOffset? Ts(int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
        string? Str(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return new AlertRecord(
            r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
            Enum.Parse<AlertState>(r.GetString(5), ignoreCase: true), r.GetString(6),
            JsonSerializer.Deserialize(r.GetString(7), AlertJson.Default.DictionaryStringString) ?? [],
            Enum.Parse<AlertSourceTrust>(r.GetString(8), ignoreCase: true), r.GetString(9), Str(10),
            r.GetFieldValue<DateTimeOffset>(11), Ts(12), Str(13), Ts(14), Ts(15), Ts(16), Ts(17), r.GetInt32(18), r.GetFieldValue<DateTimeOffset>(19));
    }
}

[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class AlertJson : JsonSerializerContext;
