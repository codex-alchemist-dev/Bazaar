using System.Text;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Tests.Souls;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Kanban.Data;

/// <summary>
/// task_events.payload is sealed (doc 63 section 9, class A) and the fields SQL reads (from, to, due_at) sit in plain columns beside it
/// (migration kanban/0006). Ciphertext at rest, opened on read, a moved row fails closed, rows from before the migration still read, and the
/// SQL readers (deadline scan, transitions, event source) work on sealed rows.
/// </summary>
public sealed class TaskEventSealTests(KanbanDb db) : IClassFixture<KanbanDb>
{
    private const string _canary = "CANARY-task-event-seal-7731";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private async Task<(Guid Id, Guid Project)> AddTaskAsync(DateTimeOffset? dueAt = null)
    {
        var (gcId, _) = await db.CreateGcWithMessageAsync();
        var id = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await new TaskRepository(db.DataSource).InsertAsync(tx,
            new NewTask(id, project, "Task", TaskState.InProgress, null, TaskGate.None, gcId, null, dueAt), Ct);
        await tx.CommitAsync(Ct);
        return (id, project);
    }

    private async Task<long> AppendAsync(TaskEventRepository repo, Guid task, string kind, string payload)
    {
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        var seq = await repo.AppendAsync(tx, new NewTaskEvent(task, kind, "system", payload), Ct);
        await tx.CommitAsync(Ct);
        return seq;
    }

    /// <summary>Writes a row as an old (pre-migration) writer would: the plain payload and nothing in the plain columns.</summary>
    private async Task<long> InsertPlainAsync(Guid task, string kind, string payload)
    {
        await using var cmd = db.DataSource.CreateCommand("INSERT INTO task_events (task_id, kind, actor, payload) VALUES ($1, $2, 'system', $3::jsonb) RETURNING seq");
        cmd.Parameters.AddWithValue(task);
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.AddWithValue(payload);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_payload_is_stored_as_ciphertext_with_the_queried_fields_in_plain_columns_and_read_back_as_text()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var repo = new TaskEventRepository(db.DataSource, sealer);
        var (task, _) = await AddTaskAsync();
        var seq = await AppendAsync(repo, task, TaskEventKinds.Transitioned, $$"""{"from":"ready","to":"in_progress","reason":"{{_canary}}"}""");

        await using (var cmd = db.DataSource.CreateCommand("SELECT payload, payload_ct, payload_nonce, payload_key_id, from_state, to_state, due_at FROM task_events WHERE seq = $1"))
        {
            cmd.Parameters.AddWithValue(seq);
            await using var reader = await cmd.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.True(reader.IsDBNull(0));
            Assert.DoesNotContain(_canary, Latin1(reader.GetFieldValue<byte[]>(1)), StringComparison.Ordinal);
            Assert.False(reader.IsDBNull(2));
            Assert.False(reader.IsDBNull(3));
            Assert.Equal("ready", reader.GetString(4));
            Assert.Equal("in_progress", reader.GetString(5));
            Assert.True(reader.IsDBNull(6));
        }

        // The reason is only in the sealed payload: no plain column holds it.
        await using (var scan = db.DataSource.CreateCommand("SELECT count(*) FROM task_events WHERE seq = $1 AND (from_state || to_state || actor || kind) LIKE '%' || $2 || '%'"))
        {
            scan.Parameters.AddWithValue(seq);
            scan.Parameters.AddWithValue(_canary);
            Assert.Equal(0L, (long)(await scan.ExecuteScalarAsync(Ct))!);
        }

        var read = Assert.Single(await new TaskEventRepository(db.DataSource, sealer).ListAsync(task, ct: Ct));
        Assert.Contains(_canary, read.PayloadJson, StringComparison.Ordinal);
        Assert.Contains("in_progress", read.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sealed_payload_moved_to_another_event_fails_closed()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var repo = new TaskEventRepository(db.DataSource, sealer);
        var (task, _) = await AddTaskAsync();
        var (other, _) = await AddTaskAsync();
        var seq = await AppendAsync(repo, task, TaskEventKinds.Transitioned, $$"""{"from":"ready","to":"done","reason":"{{_canary}}"}""");

        // The table cannot be updated, so a moved value is a new row that carries another row's ciphertext, under another seq and another task.
        await using (var copy = db.DataSource.CreateCommand("""
            INSERT INTO task_events (task_id, kind, actor, payload, payload_ct, payload_nonce, payload_key_id)
            SELECT $2, kind, actor, NULL, payload_ct, payload_nonce, payload_key_id FROM task_events WHERE seq = $1
            """))
        {
            copy.Parameters.AddWithValue(seq);
            copy.Parameters.AddWithValue(other);
            await copy.ExecuteNonQueryAsync(Ct);
        }

        Assert.Contains(_canary, Assert.Single(await repo.ListAsync(task, ct: Ct)).PayloadJson, StringComparison.Ordinal);
        await Assert.ThrowsAnyAsync<Exception>(async () => await repo.ListAsync(other, ct: Ct));
    }

    [Fact]
    public async Task Plain_rows_from_before_the_migration_and_sealed_rows_read_together()
    {
        SkipWithoutDatabase();
        var repo = new TaskEventRepository(db.DataSource, SoulDb.NewSealer());
        var (task, _) = await AddTaskAsync();
        var oldSeq = await InsertPlainAsync(task, TaskEventKinds.Transitioned, """{"from":"backlog","to":"ready","reason":"old"}""");
        var newSeq = await AppendAsync(repo, task, TaskEventKinds.Transitioned, """{"from":"ready","to":"in_progress"}""");

        var events = await repo.ListAsync(task, ct: Ct);

        Assert.Equal([oldSeq, newSeq], events.Select(e => e.Seq));
        Assert.Contains("\"reason\": \"old\"", events[0].PayloadJson, StringComparison.Ordinal);
        Assert.Contains("in_progress", events[1].PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_payload_forms_in_one_row_or_none_are_rejected()
    {
        SkipWithoutDatabase();
        var (task, _) = await AddTaskAsync();
        await using var both = db.DataSource.CreateCommand("INSERT INTO task_events (task_id, kind, actor, payload, payload_ct, payload_nonce, payload_key_id) VALUES ($1, 'task.created', 'system', '{}', '\\x00', '\\x00', $2)");
        both.Parameters.AddWithValue(task);
        both.Parameters.AddWithValue(Guid.CreateVersion7());
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(async () => await both.ExecuteNonQueryAsync(Ct))).SqlState);

        await using var none = db.DataSource.CreateCommand("INSERT INTO task_events (task_id, kind, actor, payload) VALUES ($1, 'task.created', 'system', NULL)");
        none.Parameters.AddWithValue(task);
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(async () => await none.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task Transitions_read_from_the_plain_columns_for_sealed_rows_and_the_payload_for_old_rows()
    {
        SkipWithoutDatabase();
        var repo = new TaskEventRepository(db.DataSource, SoulDb.NewSealer());
        var (task, project) = await AddTaskAsync();
        await InsertPlainAsync(task, TaskEventKinds.Transitioned, """{"from":"backlog","to":"ready"}""");
        await AppendAsync(repo, task, TaskEventKinds.Transitioned, $$"""{"from":"ready","to":"in_progress","reason":"{{_canary}}"}""");
        await AppendAsync(repo, task, TaskEventKinds.Created, """{"to":"backlog"}""");

        var facts = await repo.ListTransitionsAsync(project, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), Ct);

        Assert.Equal([("backlog", "ready"), ("ready", "in_progress")], facts.Select(f => (f.From, f.To)));
    }

    [Fact]
    public async Task The_deadline_scan_sees_due_passed_events_whether_sealed_or_plain()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var handler = RyuseiFudaPostgresFactory.CreateDeadlineScanHandler(db.DataSource, sealer, new DeadlineScanOptions());
        var sealedDue = new DateTimeOffset(DateTimeOffset.UtcNow.AddHours(-3).Ticks / 10 * 10, TimeSpan.Zero);
        var oldDue = new DateTimeOffset(DateTimeOffset.UtcNow.AddHours(-4).Ticks / 10 * 10, TimeSpan.Zero);
        var (sealedTask, _) = await AddTaskAsync(sealedDue);
        var (oldTask, _) = await AddTaskAsync(oldDue);
        // An old task was already announced under the plain payload; the scan must not announce it a second time.
        await InsertPlainAsync(oldTask, TaskEventKinds.DuePassed, $$"""{"due_at":"{{oldDue:O}}"}""");

        await handler.ScanAsync(Ct);
        await handler.ScanAsync(Ct);

        async Task<long> CountAsync(Guid id)
        {
            await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM task_events WHERE task_id = $1 AND kind = $2");
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(TaskEventKinds.DuePassed);
            return (long)(await cmd.ExecuteScalarAsync(Ct))!;
        }

        Assert.Equal(1L, await CountAsync(sealedTask));
        Assert.Equal(1L, await CountAsync(oldTask));
        await using var plain = db.DataSource.CreateCommand("SELECT count(*) FROM task_events WHERE task_id = $1 AND kind = $2 AND payload IS NULL AND payload_ct IS NOT NULL AND due_at = $3");
        plain.Parameters.AddWithValue(sealedTask);
        plain.Parameters.AddWithValue(TaskEventKinds.DuePassed);
        plain.Parameters.AddWithValue(sealedDue);
        Assert.Equal(1L, (long)(await plain.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task The_event_source_opens_a_sealed_payload()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.NewSealer();
        var repo = new TaskEventRepository(db.DataSource, sealer);
        var (task, project) = await AddTaskAsync();
        var seq = await AppendAsync(repo, task, TaskEventKinds.Transitioned, $$"""{"from":"ready","to":"in_progress","reason":"{{_canary}}"}""");
        var oldSeq = await InsertPlainAsync(task, TaskEventKinds.Transitioned, """{"from":"backlog","to":"ready"}""");

        var source = new PgRyuseiEventSource(db.DataSource, sealer);
        var row = await source.ReadTaskEventAsync(seq, Ct);
        var oldRow = await source.ReadTaskEventAsync(oldSeq, Ct);

        Assert.Equal(project, row!.ProjectId);
        Assert.Contains(_canary, row.Payload, StringComparison.Ordinal);
        Assert.Contains("backlog", oldRow!.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public void The_seal_context_is_the_one_the_export_reader_opens_with()
    {
        // PostgresKanbanExportSource builds this context itself (it does not reference this module); the two must stay equal.
        var task = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var context = TaskEventRepository.PayloadContext(42, task);
        Assert.Equal(new ColumnSealContext("task_events", "payload", "42", "task:10000000-0000-0000-0000-000000000001"), context);
    }
}
