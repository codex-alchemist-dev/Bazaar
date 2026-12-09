using System.Text;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Backfill;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Refs;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Souls.Postgres;
using Bazaar.Server.Tests.Souls;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.ColumnSeal;

/// <summary>
/// <c>storage seal-backfill</c> (doc 63 section 9) against a real PostgreSQL: the append-only tables (task_events, entry_ref, ryusei_fire) are
/// sealed with their trigger lifted inside each batch's transaction and enabled again before the commit, the plain columns the old payload
/// held are filled, the runtime readers return the original content, a failed batch changes nothing, and refusals happen before any change.
/// </summary>
public sealed class SealBackfillCommandTests(SealBackfillDb db) : IClassFixture<SealBackfillDb>
{
    private const string _canary = "CANARY-seal-backfill-3318";
    private const string _flags = "--maintenance --confirm-backup";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private sealed class RecordingAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }

    private sealed class Contributor(params ColumnBackfillTable[] tables) : IColumnBackfillContributor
    {
        public IReadOnlyList<ColumnBackfillTable> Tables { get; } = tables;
    }

    private static SealBackfillServices Services(NpgsqlDataSource ds, IColumnSealer sealer, RecordingAudit audit) =>
        new(ds, sealer, audit, new ColumnBackfillRegistry(
        [
            new RyuseiColumnBackfill(),
            new GcColumnBackfill(),
            new SoulsColumnBackfill(),
        ]));

    private static async Task<(int Exit, string Output)> RunAsync(SealBackfillServices services, string args)
    {
        var writer = new StringWriter();
        var exit = await SealBackfillCommand.RunAsync(args.Split(' ', StringSplitOptions.RemoveEmptyEntries), writer, services, Ct);
        return (exit, writer.ToString());
    }

    private async Task<long> ScalarAsync(string sql, params object[] args)
    {
        await using var cmd = db.DataSource.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.AddWithValue(a);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<string> ScalarTextAsync(string sql)
    {
        await using var cmd = db.DataSource.CreateCommand(sql);
        return (string)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    // Every copy of the table's row trigger is enabled ('O'), partitions included.
    private Task<long> NotEnabledAsync(string name) =>
        ScalarAsync("SELECT count(*) FROM pg_trigger WHERE tgname = $1 AND NOT tgisinternal AND tgenabled <> 'O'", name);

    private async Task<(Guid Task, Guid Gc)> AddTaskAsync()
    {
        var gcId = Guid.CreateVersion7();
        var messageId = Guid.CreateVersion7();
        await using (var gc = db.DataSource.CreateCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'test', $2)"))
        {
            gc.Parameters.AddWithValue(gcId);
            gc.Parameters.AddWithValue(Guid.CreateVersion7());
            await gc.ExecuteNonQueryAsync(Ct);
        }

        await using (var msg = db.DataSource.CreateCommand("INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, 1, $3)"))
        {
            msg.Parameters.AddWithValue(gcId);
            msg.Parameters.AddWithValue(messageId);
            msg.Parameters.AddWithValue(Guid.CreateVersion7());
            await msg.ExecuteNonQueryAsync(Ct);
        }

        var id = Guid.CreateVersion7();
        await using var conn = await db.DataSource.OpenConnectionAsync(Ct);
        await using var tx = await conn.BeginTransactionAsync(Ct);
        await new TaskRepository(db.DataSource).InsertAsync(tx,
            new NewTask(id, Guid.CreateVersion7(), "Task", TaskState.InProgress, null, TaskGate.None, gcId, null, null), Ct);
        await tx.CommitAsync(Ct);
        return (id, gcId);
    }

    private async Task<long> InsertPlainEventAsync(Guid task, string payload)
    {
        await using var cmd = db.DataSource.CreateCommand("INSERT INTO task_events (task_id, kind, actor, payload) VALUES ($1, 'task.transitioned', 'system', $2::jsonb) RETURNING seq");
        cmd.Parameters.AddWithValue(task);
        cmd.Parameters.AddWithValue(payload);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<Guid> InsertPlainFireAsync(Guid trigger, DateTimeOffset scheduledFor, string? cause)
    {
        await using var cmd = db.DataSource.CreateCommand("INSERT INTO ryusei_fire (trigger_id, scheduled_for, outcome, cause) VALUES ($1, $2, 'woke', $3::jsonb) RETURNING fire_id");
        cmd.Parameters.AddWithValue(trigger);
        cmd.Parameters.AddWithValue(scheduledFor);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)cause ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        return (Guid)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<Guid> InsertTriggerAsync()
    {
        await using var cmd = db.DataSource.CreateCommand("""
            INSERT INTO ryusei_trigger (project_id, created_by, kind, target_agent_ids, purpose, spec, ping_mode, state)
            VALUES ($1, $2, 'timer', $3, 'old', '{}'::jsonb, 'none', 'active') RETURNING trigger_id
            """);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(new[] { Guid.CreateVersion7() });
        return (Guid)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task AssertRuntimeUpdateRefusedAsync(string sql, params object[] args)
    {
        await using var cmd = db.DataSource.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.AddWithValue(a);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync(Ct));
        Assert.Equal("23001", ex.SqlState);
    }

    // A hash of every column the backfill must not touch, so a statement that changes any other column fails the test.
    private Task<string> OtherColumnsAsync(string table) => ScalarTextAsync(table switch
    {
        "task_events" => "SELECT coalesce(md5(string_agg(row(seq, task_id, kind, actor, at)::text, '|' ORDER BY seq)), '') FROM task_events",
        "ryusei_fire" => "SELECT coalesce(md5(string_agg(row(fire_id, trigger_id, scheduled_for, outcome, gc_seq, at)::text, '|' ORDER BY fire_id)), '') FROM ryusei_fire",
        _ => "SELECT coalesce(md5(string_agg(row(gc_id, seq, ref_kind, ref_id)::text, '|' ORDER BY gc_id, seq, ref_kind, ref_id)), '') FROM entry_ref",
    });

    [Fact]
    public async Task Task_events_are_sealed_with_the_trigger_lifted_only_inside_each_batch()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.Shared;
        var audit = new RecordingAudit();
        using var services = Services(db.DataSource, sealer, audit);
        var (task, _) = await AddTaskAsync();
        var seqs = new List<long>();
        for (var i = 0; i < 5; i++)
            seqs.Add(await InsertPlainEventAsync(task, $$"""{"from":"ready","to":"in_progress","reason":"{{_canary}}{{i}}","due_at":"2026-12-24T10:00:00+00:00"}"""));

        // The runtime cannot seal them: the trigger refuses the UPDATE, even for the owner.
        await AssertRuntimeUpdateRefusedAsync("UPDATE task_events SET payload = NULL WHERE seq = $1", seqs[0]);

        var before = await OtherColumnsAsync("task_events");
        var plan = await RunAsync(services, "--table task_events --plan");
        Assert.Equal(0, plan.Exit);
        Assert.Contains("task_events.payload: ", plan.Output, StringComparison.Ordinal);
        Assert.Equal(5L, await ScalarAsync("SELECT count(*) FROM task_events WHERE payload IS NOT NULL AND task_id = $1", task));
        Assert.Empty(audit.Entries);

        var run = await RunAsync(services, $"--table task_events --batch 2 {_flags}");

        Assert.Equal(0, run.Exit);
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM task_events WHERE payload IS NOT NULL"));
        Assert.Equal(5L, await ScalarAsync("SELECT count(*) FROM task_events WHERE task_id = $1 AND payload_ct IS NOT NULL AND payload_nonce IS NOT NULL AND payload_key_id IS NOT NULL", task));
        Assert.Equal(5L, await ScalarAsync("SELECT count(*) FROM task_events WHERE task_id = $1 AND from_state = 'ready' AND to_state = 'in_progress' AND due_at = '2026-12-24T10:00:00Z'", task));
        Assert.Equal(0L, await NotEnabledAsync(AppendOnlyBackfillAllowlist.TaskEventsAppendOnly));
        Assert.Equal(before, await OtherColumnsAsync("task_events"));
        await AssertRuntimeUpdateRefusedAsync("UPDATE task_events SET actor = 'x' WHERE seq = $1", seqs[0]);

        var events = await new TaskEventRepository(db.DataSource, sealer).ListAsync(task, ct: Ct);
        Assert.Equal(seqs, events.Select(e => e.Seq));
        for (var i = 0; i < 5; i++)
            Assert.Contains(_canary + i, events[i].PayloadJson, StringComparison.Ordinal);

        Assert.Equal(1, audit.Entries.Count(e => e.Kind == SealBackfillCommand.TriggerLiftedAuditKind));
        Assert.Equal(1, audit.Entries.Count(e => e.Kind == SealBackfillCommand.TriggerRestoredAuditKind));
        Assert.True(audit.Entries.Count(e => e.Kind == SealBackfillCommand.BatchAuditKind) >= 3);
        Assert.DoesNotContain(audit.Entries, e => e.Payload.Contains(_canary, StringComparison.Ordinal));
        Assert.Contains("\"enabled\":true", audit.Entries.Single(e => e.Kind == SealBackfillCommand.TriggerRestoredAuditKind).Payload, StringComparison.Ordinal);

        // Idempotent: a second run finds nothing to do.
        var again = await RunAsync(services, $"--table task_events {_flags}");
        Assert.Equal(0, again.Exit);
        Assert.Contains("0 rows sealed", again.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Entry_refs_on_partitions_are_sealed_and_the_media_type_is_filled()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.Shared;
        var audit = new RecordingAudit();
        using var services = Services(db.DataSource, sealer, audit);
        var gcs = new List<Guid>();
        for (var i = 0; i < 4; i++)
            gcs.Add(await db.CreateGcAsync());
        foreach (var gc in gcs)
        {
            await InsertPlainRefAsync(gc, 1, "blob", "hash-1", $$"""{"mediaType":"image/png","name":"{{_canary}}"}""");
            await InsertPlainRefAsync(gc, 1, "pr", "o/r#1", """{"state":"open"}""");
        }

        await AssertRuntimeUpdateRefusedAsync("UPDATE entry_ref SET snapshot = '{}' WHERE gc_id = $1", gcs[0]);
        var before = await OtherColumnsAsync("entry_ref");

        var run = await RunAsync(services, $"--table entry_ref --batch 3 {_flags}");

        Assert.Equal(0, run.Exit);
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM entry_ref WHERE snapshot IS NOT NULL"));
        Assert.Equal(4L, await ScalarAsync("SELECT count(*) FROM entry_ref WHERE gc_id = ANY($1) AND media_type = 'image/png' AND snapshot_ct IS NOT NULL", gcs.ToArray()));
        Assert.Equal(4L, await ScalarAsync("SELECT count(*) FROM entry_ref WHERE gc_id = ANY($1) AND media_type IS NULL AND ref_kind = 'pr' AND snapshot_ct IS NOT NULL", gcs.ToArray()));
        Assert.Equal(0L, await NotEnabledAsync(AppendOnlyBackfillAllowlist.EntryRefAppendOnly));
        Assert.Equal(before, await OtherColumnsAsync("entry_ref"));
        await AssertRuntimeUpdateRefusedAsync("UPDATE entry_ref SET media_type = 'x' WHERE gc_id = $1", gcs[0]);

        var store = new EntryRefStore(db.DataSource, sealer);
        foreach (var gc in gcs)
        {
            var refs = await store.GetForMessageAsync(gc, 1, Ct);
            Assert.Equal(2, refs.Count);
            Assert.Contains(_canary, refs.Single(r => r.RefKind == "blob").SnapshotJson, StringComparison.Ordinal);
            Assert.Contains("open", refs.Single(r => r.RefKind == "pr").SnapshotJson, StringComparison.Ordinal);
        }
    }

    private async Task InsertPlainRefAsync(Guid gc, long seq, string kind, string refId, string snapshot)
    {
        await using var cmd = db.DataSource.CreateCommand("INSERT INTO entry_ref (gc_id, seq, ref_kind, ref_id, snapshot) VALUES ($1, $2, $3, $4, $5::jsonb)");
        cmd.Parameters.AddWithValue(gc);
        cmd.Parameters.AddWithValue(seq);
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.AddWithValue(refId);
        cmd.Parameters.AddWithValue(snapshot);
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Ryusei_fire_causes_are_sealed_and_a_fire_with_no_cause_stays_as_it_is()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.Shared;
        var audit = new RecordingAudit();
        using var services = Services(db.DataSource, sealer, audit);
        var trigger = await InsertTriggerAsync();
        var at = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var fires = new List<Guid>();
        for (var i = 0; i < 3; i++)
            fires.Add(await InsertPlainFireAsync(trigger, at.AddMinutes(i), $$"""{"why":"{{_canary}}{{i}}"}"""));
        var noCause = await InsertPlainFireAsync(trigger, at.AddMinutes(10), null);

        await AssertRuntimeUpdateRefusedAsync("UPDATE ryusei_fire SET cause = NULL WHERE fire_id = $1", fires[0]);
        var before = await OtherColumnsAsync("ryusei_fire");

        var run = await RunAsync(services, $"--table ryusei_fire --batch 2 {_flags}");

        Assert.Equal(0, run.Exit);
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM ryusei_fire WHERE cause IS NOT NULL"));
        Assert.Equal(3L, await ScalarAsync("SELECT count(*) FROM ryusei_fire WHERE trigger_id = $1 AND cause_ct IS NOT NULL", trigger));
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM ryusei_fire WHERE fire_id = $1 AND cause IS NULL AND cause_ct IS NULL", noCause));
        Assert.Equal(0L, await NotEnabledAsync(AppendOnlyBackfillAllowlist.RyuseiFireAppendOnly));
        Assert.Equal(before, await OtherColumnsAsync("ryusei_fire"));
        for (var i = 0; i < 3; i++)
            Assert.Contains(_canary + i, (await RyuseiFireRepository.ReadCauseAsync(db.DataSource, sealer, fires[i], Ct))!, StringComparison.Ordinal);
        Assert.Null(await RyuseiFireRepository.ReadCauseAsync(db.DataSource, sealer, noCause, Ct));
    }

    [Fact]
    public async Task A_batch_that_fails_inside_the_transaction_leaves_the_trigger_enabled_and_every_row_unchanged_and_a_rerun_resumes()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.Shared;
        var (task, _) = await AddTaskAsync();
        for (var i = 0; i < 4; i++)
            await InsertPlainEventAsync(task, $$"""{"from":"a","to":"b","reason":"{{_canary}}"}""");
        var plainBefore = await ScalarAsync("SELECT count(*) FROM task_events WHERE payload IS NOT NULL");
        var before = await OtherColumnsAsync("task_events");

        // The derived value is not a timestamp, so the UPDATE itself fails while the trigger is disabled.
        var broken = TaskEventRepository.BackfillSpec with { Derived = [new DerivedColumn("due_at", _ => "not a timestamp")] };
        await Assert.ThrowsAnyAsync<Exception>(() => ColumnBackfill.RunAppendOnlyAsync(
            db.DataSource, sealer, broken, AppendOnlyBackfillAllowlist.Find("task_events")!, 2, observer: null, Ct));

        Assert.Equal(0L, await NotEnabledAsync(AppendOnlyBackfillAllowlist.TaskEventsAppendOnly));
        Assert.Equal(plainBefore, await ScalarAsync("SELECT count(*) FROM task_events WHERE payload IS NOT NULL"));
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM task_events WHERE task_id = $1 AND payload_ct IS NOT NULL", task));
        Assert.Equal(before, await OtherColumnsAsync("task_events"));
        await AssertRuntimeUpdateRefusedAsync("UPDATE task_events SET actor = 'x' WHERE task_id = $1", task);

        // A spec that throws while sealing (before the transaction opens) fails the same way.
        var calls = 0;
        var throwing = TaskEventRepository.BackfillSpec with
        {
            ContextFor = (key, extras) => ++calls == 2 ? throw new InvalidOperationException("injected") : TaskEventRepository.BackfillSpec.ContextFor(key, extras),
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => ColumnBackfill.RunAppendOnlyAsync(
            db.DataSource, sealer, throwing, AppendOnlyBackfillAllowlist.Find("task_events")!, 2, observer: null, Ct));
        Assert.Equal(0L, await NotEnabledAsync(AppendOnlyBackfillAllowlist.TaskEventsAppendOnly));
        Assert.Equal(plainBefore, await ScalarAsync("SELECT count(*) FROM task_events WHERE payload IS NOT NULL"));

        // The real run picks up where the failed ones stopped (the plain rows are the cursor).
        using var services = Services(db.DataSource, sealer, new RecordingAudit());
        Assert.Equal(0, (await RunAsync(services, $"--table task_events --batch 3 {_flags}")).Exit);
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM task_events WHERE payload IS NOT NULL"));
        Assert.Equal(4L, await ScalarAsync("SELECT count(*) FROM task_events WHERE task_id = $1 AND payload_ct IS NOT NULL", task));
    }

    [Fact]
    public async Task A_table_that_is_not_on_the_allowlist_is_refused_before_any_statement()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.Shared;
        var spec = new CompositeColumnBackfillSpec("gc_event", ["gc_id", "seq"], "payload", "payload_ct", "payload_nonce", "payload_key_id", [],
            (_, _) => new ColumnSealContext("gc_event", "payload", "x", "x"));

        await Assert.ThrowsAsync<ColumnBackfillRefusedException>(() => ColumnBackfill.RunAppendOnlyAsync(
            db.DataSource, sealer, spec, new AppendOnlyTable("gc_event", ["gc_event_append_only"]), 10, observer: null, Ct));
        // Right table, a trigger name nobody listed: also refused (the names are code, never input).
        await Assert.ThrowsAsync<ColumnBackfillRefusedException>(() => ColumnBackfill.RunAppendOnlyAsync(
            db.DataSource, sealer, TaskEventRepository.BackfillSpec, new AppendOnlyTable("task_events", ["task_events_no_truncate"]), 10, observer: null, Ct));
        // A spec for one table under another table's allowlist entry.
        await Assert.ThrowsAsync<ColumnBackfillRefusedException>(() => ColumnBackfill.RunAppendOnlyAsync(
            db.DataSource, sealer, spec, AppendOnlyBackfillAllowlist.Find("task_events")!, 10, observer: null, Ct));

        using var services = Services(db.DataSource, sealer, new RecordingAudit());
        var cli = await RunAsync(services, $"--table gc_event {_flags}");
        Assert.Equal(1, cli.Exit);
        Assert.Contains("has no seal backfill", cli.Output, StringComparison.Ordinal);
        Assert.Equal(["task_events", "entry_ref", "ryusei_fire", "broker_revocation"], AppendOnlyBackfillAllowlist.All.Select(t => t.Table));
    }

    [Theory]
    [InlineData("--table task_events")]
    [InlineData("--table task_events --maintenance")]
    [InlineData("--table task_events --confirm-backup")]
    public async Task A_run_without_both_flags_is_refused_and_changes_nothing(string args)
    {
        SkipWithoutDatabase();
        var audit = new RecordingAudit();
        using var services = Services(db.DataSource, SoulDb.Shared, audit);
        var (task, _) = await AddTaskAsync();
        await InsertPlainEventAsync(task, """{"from":"a","to":"b"}""");

        var result = await RunAsync(services, args);

        Assert.Equal(1, result.Exit);
        Assert.Contains("refused", result.Output, StringComparison.Ordinal);
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM task_events WHERE task_id = $1 AND payload IS NOT NULL", task));
        Assert.Empty(audit.Entries);

        // Clean up so the other tests' invariants hold.
        Assert.Equal(0, (await RunAsync(services, $"--table task_events {_flags}")).Exit);
    }

    [Fact]
    public async Task Soul_versions_are_sealed_through_the_command_and_the_service_reads_them()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.Shared;
        var audit = new RecordingAudit();
        using var services = Services(db.DataSource, sealer, audit);
        var soul = Guid.NewGuid();
        var sha = new string('a', 64);
        for (var v = 1; v <= 3; v++)
        {
            await using var cmd = db.DataSource.CreateCommand(
                "INSERT INTO soul_versions (soul_id, version, parent_version, charter_sha256, preferences, content_sha256, author, reason) VALUES ($1, $2, $3, $4, $5, $4, 'owner', 'old')");
            cmd.Parameters.AddWithValue(soul);
            cmd.Parameters.AddWithValue(v);
            cmd.Parameters.AddWithValue(v == 1 ? DBNull.Value : v - 1);
            cmd.Parameters.AddWithValue(sha);
            cmd.Parameters.AddWithValue($$"""{"note":"{{_canary}}{{v}}"}""");
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        var run = await RunAsync(services, $"--table soul_versions --batch 2 {_flags}");

        Assert.Equal(0, run.Exit);
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM soul_versions WHERE soul_id = $1 AND preferences IS NOT NULL", soul));
        var service = new SoulVersioningService(db.DataSource, sealer);
        Assert.Contains(_canary + "2", (await service.GetAsync(soul, 2, Ct))!.PreferencesJson, StringComparison.Ordinal);
        Assert.Equal(3, (await service.ListAsync(soul, Ct)).Count);
        Assert.Contains(audit.Entries, e => e.Kind == SealBackfillCommand.BatchAuditKind);
        // soul_versions is not an append-only allowlist table: no trigger entries.
        Assert.DoesNotContain(audit.Entries, e => e.Kind == SealBackfillCommand.TriggerLiftedAuditKind);
    }

    [Fact]
    public async Task Verify_reports_clean_after_a_backfill_and_not_clean_for_plain_rows_or_a_disabled_trigger()
    {
        SkipWithoutDatabase();
        var sealer = SoulDb.Shared;
        using var services = Services(db.DataSource, sealer, new RecordingAudit());
        var (task, _) = await AddTaskAsync();
        await InsertPlainEventAsync(task, """{"from":"a","to":"b"}""");

        var dirty = await RunAsync(services, "verify --table task_events");
        Assert.Equal(1, dirty.Exit);
        Assert.Contains("verify: NOT clean", dirty.Output, StringComparison.Ordinal);

        Assert.Equal(0, (await RunAsync(services, $"--table task_events {_flags}")).Exit);
        var clean = await RunAsync(services, "verify --table task_events");
        Assert.Equal(0, clean.Exit);
        Assert.Contains("verify: clean", clean.Output, StringComparison.Ordinal);
        // The database is shared by the tests of this class, so earlier tests may have sealed more rows: at least this run's row was opened.
        Assert.Matches(@"sampled [1-9]\d*,", clean.Output);

        await using (var disable = db.DataSource.CreateCommand("ALTER TABLE ryusei_fire DISABLE TRIGGER ryusei_fire_append_only"))
            await disable.ExecuteNonQueryAsync(Ct);
        try
        {
            var lifted = await RunAsync(services, "verify --table task_events");
            Assert.Equal(1, lifted.Exit);
            Assert.Contains("ryusei_fire (ryusei_fire_append_only): NOT ENABLED", lifted.Output, StringComparison.Ordinal);
            // A run also refuses to start on a table whose guard is not enabled.
            var refused = await RunAsync(services, $"--table ryusei_fire {_flags}");
            Assert.Equal(1, refused.Exit);
        }
        finally
        {
            await using var enable = db.DataSource.CreateCommand("ALTER TABLE ryusei_fire ENABLE TRIGGER ryusei_fire_append_only");
            await enable.ExecuteNonQueryAsync(Ct);
        }

        Assert.Equal(0L, await NotEnabledAsync(AppendOnlyBackfillAllowlist.RyuseiFireAppendOnly));
    }

    [Fact]
    public async Task Whole_database_plan_and_verify_skip_tables_of_components_that_are_not_installed()
    {
        SkipWithoutDatabase();
        // An empty database: no component created any table, as when every component is disabled.
        await using var empty = await PgTestDatabase.CreateAsync("seal_missing", (_, _) => Task.CompletedTask, Ct);
        using var services = Services(empty.DataSource, SoulDb.Shared, new RecordingAudit());

        var verify = await RunAsync(services, "verify");
        Assert.Equal(0, verify.Exit);
        Assert.Contains("verify: clean", verify.Output, StringComparison.Ordinal);
        Assert.Contains("task_events: table not present (component not installed), skipped", verify.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("NOT ENABLED", verify.Output, StringComparison.Ordinal);

        var plan = await RunAsync(services, "--plan");
        Assert.Equal(0, plan.Exit);
        Assert.Contains("table not present", plan.Output, StringComparison.Ordinal);

        // Asking for one table that is missing is still an error, not a silent skip.
        var named = await RunAsync(services, "verify --table task_events");
        Assert.NotEqual(0, named.Exit);
    }

    [Fact]
    public async Task The_plan_prints_counts_only_and_touches_nothing()
    {
        SkipWithoutDatabase();
        var audit = new RecordingAudit();
        using var services = Services(db.DataSource, SoulDb.Shared, audit);
        var (task, _) = await AddTaskAsync();
        await InsertPlainEventAsync(task, $$"""{"from":"a","to":"b","reason":"{{_canary}}"}""");

        var plan = await RunAsync(services, "--plan");

        Assert.Equal(0, plan.Exit);
        Assert.DoesNotContain(_canary, plan.Output, StringComparison.Ordinal);
        Assert.Contains("task_events.payload: ", plan.Output, StringComparison.Ordinal);
        Assert.Contains("append-only", plan.Output, StringComparison.Ordinal);
        Assert.Contains("nothing was changed", plan.Output, StringComparison.Ordinal);
        Assert.Empty(audit.Entries);
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM task_events WHERE task_id = $1 AND payload IS NOT NULL", task));
        Assert.Equal(0, (await RunAsync(services, $"--table task_events {_flags}")).Exit);
    }

    [Fact]
    public async Task Wipe_plain_pages_is_refused_without_the_flags_and_while_plain_rows_remain_and_runs_vacuum_full_after_the_backfill()
    {
        SkipWithoutDatabase();
        var audit = new RecordingAudit();
        using var services = Services(db.DataSource, SoulDb.Shared, audit);
        var (task, _) = await AddTaskAsync();
        await InsertPlainEventAsync(task, $$"""{"from":"a","to":"b","reason":"{{_canary}}"}""");

        var noFlags = await RunAsync(services, "--table task_events --wipe-plain-pages");
        Assert.Equal(1, noFlags.Exit);
        Assert.Contains("--maintenance", noFlags.Output, StringComparison.Ordinal);
        var plain = await RunAsync(services, $"--table task_events --wipe-plain-pages {_flags}");
        Assert.Equal(1, plain.Exit);
        Assert.Contains("plain rows", plain.Output, StringComparison.Ordinal);
        var noTable = await RunAsync(services, $"--wipe-plain-pages {_flags}");
        Assert.Equal(1, noTable.Exit);
        var withVerify = await RunAsync(services, "verify --wipe-plain-pages");
        Assert.Equal(1, withVerify.Exit);
        Assert.Empty(audit.Entries);

        Assert.Equal(0, (await RunAsync(services, $"--table task_events {_flags}")).Exit);
        audit.Entries.Clear();
        var wipe = await RunAsync(services, $"--table task_events --wipe-plain-pages {_flags}");

        Assert.Equal(0, wipe.Exit);
        Assert.Contains("VACUUM FULL task_events done", wipe.Output, StringComparison.Ordinal);
        Assert.Contains("secure-removal", wipe.Output, StringComparison.Ordinal);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(SealBackfillCommand.WipePlainPagesAuditKind, entry.Kind);
        Assert.Contains("\"table\":\"task_events\"", entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(_canary, entry.Payload, StringComparison.Ordinal);
        Assert.Equal(0L, await NotEnabledAsync(AppendOnlyBackfillAllowlist.TaskEventsAppendOnly));
    }

    [Fact]
    public void The_feature_modules_contribute_every_table_the_doc_names()
    {
        var registry = new ColumnBackfillRegistry(
        [
            new SoulsColumnBackfill(),
            new Bazaar.Server.Security.Approvals.Db.ApprovalColumnBackfill(),
            new Bazaar.Server.Agents.Postgres.AgentTurnColumnBackfill(),
            new RyuseiColumnBackfill(),
            new Bazaar.Server.Community.Actions.CommunityColumnBackfill(),
            new GcColumnBackfill(),
            new Bazaar.Server.OwnerRecovery.Postgres.OwnerRecoveryColumnBackfill(),
            new Bazaar.Server.CredentialBroker.Postgres.CredentialBrokerColumnBackfill(),
        ]);

        Assert.Equal(
            ["approval", "broker_revocation", "community_action", "entry_ref", "owner_recovery_event", "ryusei_fire", "ryusei_trigger", "soul_versions", "task_events", "turn", "turn_step"],
            registry.Names);
        Assert.Equal(2, registry.Find("approval")!.Count);
        Assert.Equal(["from_state", "to_state", "due_at"], TaskEventRepository.BackfillSpec.Derived!.Select(d => d.Column));
        Assert.Equal(["media_type"], EntryRefStore.BackfillSpec.Derived!.Select(d => d.Column));
        Assert.Equal(["gc_id", "seq", "ref_kind", "ref_id"], EntryRefStore.BackfillSpec.KeyColumns);
    }
}
