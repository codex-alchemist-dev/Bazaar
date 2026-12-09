using System.Globalization;
using System.Text.Json;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// Append-only access to <c>task_events</c> (doc 12, Events). Rows are written in the same transaction as the change they describe.
/// The payload is sealed (doc 63 section 9, class A); the three fields SQL reads (<c>from</c>, <c>to</c>, <c>due_at</c>) are also written
/// to plain structure columns. Rows from before migration kanban/0006 keep a plain payload and are read as they are.
/// </summary>
public sealed class TaskEventRepository(NpgsqlDataSource dataSource, IColumnSealer sealer)
{
    private const string _allocateSeqSql = "SELECT nextval('task_events_seq_seq')";

    // The seq is allocated first because it is the row key the seal binds to; the payload column stays NULL.
    private const string _appendSql = """
        INSERT INTO task_events (seq, task_id, kind, actor, payload, from_state, to_state, due_at, payload_ct, payload_nonce, payload_key_id)
        VALUES (@seq, @task_id, @kind, @actor, NULL, @from_state, @to_state, @due_at, @payload_ct, @payload_nonce, @payload_key_id)
        """;

    /// <summary>The seal context of an event payload (doc 63 section 9, class A): bound to the table, column, the event's seq and its task, so a value cannot be moved.</summary>
    public static ColumnSealContext PayloadContext(long seq, Guid taskId) =>
        new("task_events", "payload", seq.ToString(CultureInfo.InvariantCulture), "task:" + taskId.ToString("D"));

    /// <summary>
    /// How the privileged backfill seals payloads written before migration kanban/0006 (doc 63 section 9, "Append-only tables"). The key is
    /// <c>seq</c> and the task id completes the scope. The three plain fields are filled from the old payload by the same code the writer uses.
    /// </summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "task_events", ["seq"], "payload", "payload_ct", "payload_nonce", "payload_key_id",
        ["task_id"],
        (key, extras) => PayloadContext(long.Parse(key[0], CultureInfo.InvariantCulture), Guid.Parse(extras[0]!)),
        [
            new DerivedColumn("from_state", json => PlainFields(json).From),
            new DerivedColumn("to_state", json => PlainFields(json).To),
            new DerivedColumn("due_at", json => PlainFields(json).DueAt?.ToUniversalTime()),
        ]);

    /// <summary>
    /// Reads a payload as JSON text from a reader positioned on a row: opened when sealed, as stored when the row is from before migration
    /// kanban/0006. <paramref name="plainOrdinal"/> is <c>payload::text</c> and the three sealed columns follow at <paramref name="sealedOrdinal"/>.
    /// </summary>
    public static async Task<string> ReadPayloadAsync(
        IColumnSealer sealer, NpgsqlDataReader reader, int plainOrdinal, int sealedOrdinal, long seq, Guid taskId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sealer);
        ArgumentNullException.ThrowIfNull(reader);
        return await SealedJson.ReadAsync(sealer, reader, plainOrdinal, sealedOrdinal, PayloadContext(seq, taskId), ct).ConfigureAwait(false) ?? "{}";
    }

    /// <summary>The fields SQL reads, taken from the payload JSON. Anything absent, not a string or not a timestamp is null.</summary>
    public static (string? From, string? To, DateTimeOffset? DueAt) PlainFields(string payloadJson)
    {
        using var document = JsonDocument.Parse(payloadJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return default;
        string? Text(string name) =>
            document.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var due = Text("due_at") is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : (DateTimeOffset?)null;
        return (Text("from"), Text("to"), due);
    }

    /// <summary>
    /// Channel for task-event wake hints (doc 12, WP8). A notification is a hint only: consumers read the event rows.
    /// </summary>
    public const string NotifyChannel = TaskEventKinds.NotifyChannel;

    /// <summary>
    /// Appends one event and returns its seq, then sends a <c>NOTIFY</c> on <see cref="NotifyChannel"/> inside the same
    /// transaction. PostgreSQL delivers the notification only when the transaction commits, so a rolled-back change is
    /// never announced. Nothing here can update or delete an event.
    /// </summary>
    public async Task<long> AppendAsync(NpgsqlTransaction tx, NewTaskEvent taskEvent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(taskEvent);
        long seq;
        await using (var allocate = KanbanCommands.Create(dataSource, tx, _allocateSeqSql))
        {
            seq = (long)(await allocate.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }

        var (from, to, dueAt) = PlainFields(taskEvent.PayloadJson);
        var sealedPayload = await SealedJson.SealAsync(sealer, taskEvent.PayloadJson, PayloadContext(seq, taskEvent.TaskId), ct).ConfigureAwait(false);
        await using (var cmd = KanbanCommands.Create(dataSource, tx, _appendSql))
        {
            cmd.Parameters.AddWithValue("seq", seq);
            cmd.Parameters.AddWithValue("task_id", taskEvent.TaskId);
            cmd.Parameters.AddWithValue("kind", taskEvent.Kind);
            cmd.Parameters.AddWithValue("actor", taskEvent.Actor);
            cmd.Parameters.AddWithValue("from_state", (object?)from ?? DBNull.Value);
            cmd.Parameters.AddWithValue("to_state", (object?)to ?? DBNull.Value);
            cmd.Parameters.AddWithValue("due_at", (object?)dueAt ?? DBNull.Value);
            SealedJson.AddParameters(cmd.Parameters, "payload", sealedPayload);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var notify = KanbanCommands.Create(dataSource, tx, "SELECT pg_notify(@channel, @payload)");
        notify.Parameters.AddWithValue("channel", NotifyChannel);
        notify.Parameters.AddWithValue("payload", $"{{\"task_id\":\"{taskEvent.TaskId:D}\",\"seq\":{seq},\"kind\":\"{taskEvent.Kind}\"}}");
        await notify.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return seq;
    }

    /// <summary>Events of one task with seq greater than <paramref name="afterSeq"/>, oldest first, at most <paramref name="limit"/>.</summary>
    public async Task<IReadOnlyList<TaskEventRecord>> ListAsync(Guid taskId, long afterSeq = 0, int limit = 100, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        await using var cmd = dataSource.CreateCommand("""
            SELECT seq, task_id, kind, actor, payload::text, payload_ct, payload_nonce, payload_key_id, at FROM task_events
            WHERE task_id = @task_id AND seq > @after_seq
            ORDER BY seq
            LIMIT @limit
            """);
        cmd.Parameters.AddWithValue("task_id", taskId);
        cmd.Parameters.AddWithValue("after_seq", afterSeq);
        cmd.Parameters.AddWithValue("limit", limit);
        var result = new List<TaskEventRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new TaskEventRecord(
                reader.GetInt64(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                await ReadPayloadAsync(sealer, reader, 4, 5, reader.GetInt64(0), reader.GetGuid(1), ct).ConfigureAwait(false),
                reader.GetFieldValue<DateTimeOffset>(8)));
        }

        return result;
    }
    /// <summary>
    /// Column moves (<c>task.transitioned</c>) of the project's tasks in <c>[fromInclusive, toExclusive)</c>, oldest first. Reads the
    /// <c>from_state</c> and <c>to_state</c> columns (rows from before kanban/0006 fall back to the plain payload). Used by project health (doc 25).
    /// </summary>
    public async Task<IReadOnlyList<TaskTransitionFact>> ListTransitionsAsync(Guid projectId, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("""
            SELECT e.task_id, COALESCE(e.from_state, e.payload ->> 'from'), COALESCE(e.to_state, e.payload ->> 'to'), e.at
            FROM task_events e
            JOIN tasks t ON t.id = e.task_id
            WHERE t.project_id = @project_id AND e.kind = @kind AND e.at >= @from AND e.at < @to
            ORDER BY e.seq
            """);
        cmd.Parameters.AddWithValue("project_id", projectId);
        cmd.Parameters.AddWithValue("kind", TaskEventKinds.Transitioned);
        cmd.Parameters.AddWithValue("from", fromInclusive);
        cmd.Parameters.AddWithValue("to", toExclusive);
        var result = new List<TaskTransitionFact>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (reader.IsDBNull(1) || reader.IsDBNull(2))
                continue;
            result.Add(new TaskTransitionFact(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3)));
        }

        return result;
    }
}
