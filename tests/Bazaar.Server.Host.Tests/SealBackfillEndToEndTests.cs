using System.Text;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Backfill;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Refs;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Security.Approvals.Db;
using Bazaar.Server.Souls.Postgres;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// <c>storage seal-backfill</c> through the real host subcommand (doc 63 section 9, "Sealing what is already written"): a real KEK file in a boot
/// root, a database built by the real migration chain, old plain rows in five tables (three of them append-only, trigger live), then
/// <c>--plan</c>, a refused run, the run with both flags, <c>verify</c>, the runtime readers, and <c>--wipe-plain-pages</c> checked against the
/// table's heap files.
/// </summary>
public sealed class SealBackfillEndToEndTests : IDisposable
{
    private const string _canary = "CANARY-e2e-seal-backfill-7741";
    private const string _flags = "--maintenance --confirm-backup";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-seal-e2e-" + Guid.NewGuid().ToString("N"));
    private readonly string _env = "BAZAAR_SEAL_E2E_" + Guid.NewGuid().ToString("N");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_env, null);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
        ["Bazaar:Host:DataRoot"] = Path.Combine(_root, "data"),
        ["Bazaar:Host:BootRoot"] = Path.Combine(_root, "boot"),
        ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _env,
        [KekComponent.KekProviderKey] = "file",
    }).Build();

    private static async Task<(int Exit, string Output)> BackfillAsync(IConfiguration config, string args)
    {
        var writer = new StringWriter();
        var exit = await SealBackfillSubcommand.RunAsync(args.Split(' ', StringSplitOptions.RemoveEmptyEntries), writer, config, Ct);
        return (exit, writer.ToString());
    }

    private static async Task<long> CountAsync(NpgsqlDataSource ds, string sql, params object[] args)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.AddWithValue(a);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private static async Task ExecAsync(NpgsqlDataSource ds, string sql, params object[] args)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.AddWithValue(a);
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    // True when any heap file of the table (every leaf partition) holds the canary bytes. CHECKPOINT first, so dirty buffers are on disk.
    private static async Task<bool> HeapHoldsCanaryAsync(NpgsqlDataSource ds, string table)
    {
        await ExecAsync(ds, "CHECKPOINT");
        var leaves = new List<string>();
        await using (var cmd = ds.CreateCommand("SELECT relid::text FROM pg_partition_tree($1::regclass) WHERE isleaf"))
        {
            cmd.Parameters.AddWithValue(table);
            await using var r = await cmd.ExecuteReaderAsync(Ct);
            while (await r.ReadAsync(Ct))
                leaves.Add(r.GetString(0));
        }

        if (leaves.Count == 0)
            leaves.Add(table);

        var needle = Encoding.UTF8.GetBytes(_canary);
        foreach (var leaf in leaves)
        {
            await using var cmd = ds.CreateCommand("SELECT pg_read_binary_file(pg_relation_filepath($1::regclass))");
            cmd.Parameters.AddWithValue(leaf);
            var bytes = (byte[])(await cmd.ExecuteScalarAsync(Ct))!;
            if (bytes.AsSpan().IndexOf(needle) >= 0)
                return true;
        }

        return false;
    }

    [Fact]
    public async Task Seal_backfill_runs_end_to_end_through_the_host_subcommand_and_the_wipe_removes_the_plain_pages()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await PgTestDatabase.CreateAsync("sealbf_e2e", (_, _) => Task.CompletedTask, Ct);
        Environment.SetEnvironmentVariable(_env, db.ConnectionString);
        var config = Config();

        // The KEK is created the way setup creates it; the subcommand only opens it.
        using (KekComponent.OpenOrCreate(config, HostKekProviders.All) as IDisposable) { }
        var migrate = new StringWriter();
        Assert.Equal(0, await MigrateSubcommand.RunAsync([], migrate, config, Ct));

        var ds = db.DataSource;
        var (taskId, gcs) = await SeedAsync(ds);

        // --plan counts every table and changes nothing.
        var plan = await BackfillAsync(config, "--plan");
        Assert.Equal(0, plan.Exit);
        Assert.Contains("nothing was changed", plan.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(_canary, plan.Output, StringComparison.Ordinal);
        foreach (var column in new[] { "soul_versions.preferences: 3", "task_events.payload: 3", "entry_ref.snapshot: 4", "ryusei_fire.cause: 2", "ryusei_trigger.spec: 1", "approval.payload: 2", "approval.target: 2" })
            Assert.Contains(column, plan.Output, StringComparison.Ordinal);
        Assert.Equal(0L, await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE kind LIKE 'seal.backfill.%'"));

        // Without the flags the run is refused and nothing changes.
        var refused = await BackfillAsync(config, "--table soul_versions");
        Assert.Equal(1, refused.Exit);
        Assert.Contains("refused", refused.Output, StringComparison.Ordinal);
        Assert.Equal(3L, await CountAsync(ds, "SELECT count(*) FROM soul_versions WHERE preferences IS NOT NULL"));

        // A wipe before the backfill is refused too, and the plain canary is still in the heap.
        var early = await BackfillAsync(config, $"--table soul_versions --wipe-plain-pages {_flags}");
        Assert.Equal(1, early.Exit);
        Assert.Contains("still has 3 plain rows", early.Output, StringComparison.Ordinal);
        Assert.Equal(0L, await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE kind = 'seal.backfill.wipe_plain_pages'"));
        Assert.True(await HeapHoldsCanaryAsync(ds, "soul_versions"));

        foreach (var table in new[] { "soul_versions", "task_events", "entry_ref", "ryusei_fire", "ryusei_trigger", "approval" })
        {
            var run = await BackfillAsync(config, $"--table {table} --batch 2 {_flags}");
            Assert.True(run.Exit == 0, run.Output);
            var verify = await BackfillAsync(config, $"verify --table {table}");
            Assert.True(verify.Exit == 0, verify.Output);
            Assert.Contains("verify: clean", verify.Output, StringComparison.Ordinal);
        }

        var all = await BackfillAsync(config, "verify");
        Assert.True(all.Exit == 0, all.Output);

        // The audit entries went to the host's own audit log, with counts and names only.
        Assert.Equal(1L, await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE kind = 'seal.backfill.trigger_lifted' AND payload->>'table' = 'task_events'"));
        Assert.Equal(3L, await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE kind = 'seal.backfill.trigger_restored'"));
        Assert.True(await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE kind = 'seal.backfill.batch'") >= 8);
        Assert.Equal(0L, await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE payload::text LIKE '%' || $1 || '%'", _canary));
        Assert.Equal(0L, await CountAsync(ds, "SELECT count(*) FROM pg_trigger WHERE tgname IN ('task_events_append_only', 'entry_ref_append_only', 'ryusei_fire_append_only') AND tgenabled <> 'O' AND NOT tgisinternal"));

        await AssertRuntimeReadersAsync(config, ds, taskId, gcs);

        // Step 6: the old plain pages are still in the heap after the backfill (dead tuples), and gone after the wipe.
        foreach (var table in new[] { "soul_versions", "task_events", "entry_ref", "ryusei_fire", "ryusei_trigger", "approval" })
        {
            Assert.True(await HeapHoldsCanaryAsync(ds, table), $"{table}: the plain canary should still be in the heap before the wipe");
            var wipe = await BackfillAsync(config, $"--table {table} --wipe-plain-pages {_flags}");
            Assert.True(wipe.Exit == 0, wipe.Output);
            Assert.Contains("secure-removal", wipe.Output, StringComparison.Ordinal);
            Assert.False(await HeapHoldsCanaryAsync(ds, table), $"{table}: the plain canary is still in the heap after VACUUM FULL");
        }

        Assert.Equal(6L, await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE kind = 'seal.backfill.wipe_plain_pages'"));
        Assert.Equal(0L, await CountAsync(ds, "SELECT count(*) FROM audit_log WHERE kind = 'seal.backfill.wipe_plain_pages' AND payload::text LIKE '%' || $1 || '%'", _canary));
        // Rows survive the rewrite and still open.
        await AssertRuntimeReadersAsync(config, ds, taskId, gcs);
    }

    private async Task AssertRuntimeReadersAsync(IConfiguration config, NpgsqlDataSource ds, Guid taskId, List<Guid> gcs)
    {
        using var kek = KekComponent.OpenExisting(config, HostKekProviders.All) as IDisposable;
        var keks = (IKekProvider)kek!;
        using var store = new PostgresColumnDekStore(ds, keks, ColumnSealComponent.ReadOptions(config));
        var sealer = new ColumnSealer(store);

        var soul = await new SoulVersioningService(ds, sealer).GetAsync(_soul, 2, Ct);
        Assert.Contains(_canary + "-soul2", soul!.PreferencesJson, StringComparison.Ordinal);

        var events = await new TaskEventRepository(ds, sealer).ListAsync(taskId, ct: Ct);
        Assert.Equal(3, events.Count);
        for (var i = 0; i < 3; i++)
            Assert.Contains($"{_canary}-event{i}", events[i].PayloadJson, StringComparison.Ordinal);

        var refs = await new EntryRefStore(ds, sealer).GetForMessageAsync(gcs[0], 1, Ct);
        Assert.Contains(_canary, refs.Single(r => r.RefKind == "blob").SnapshotJson, StringComparison.Ordinal);

        Assert.Contains(_canary, (await RyuseiFireRepository.ReadCauseAsync(ds, sealer, _fires[0], Ct))!, StringComparison.Ordinal);

        var approval = await new PostgresApprovalStore(ds, sealer).GetAsync(_approvals[1], Ct);
        Assert.Contains(_canary, approval!.PayloadJson, StringComparison.Ordinal);
        Assert.Equal(_canary + "-target", approval.Target);
    }

    private readonly Guid _soul = Guid.NewGuid();
    private readonly List<Guid> _fires = [];
    private readonly List<Guid> _approvals = [];

    // Plain rows as they were written before the columns were sealed.
    private async Task<(Guid Task, List<Guid> Gcs)> SeedAsync(NpgsqlDataSource ds)
    {
        var sha = new string('a', 64);
        for (var v = 1; v <= 3; v++)
        {
            await ExecAsync(ds,
                "INSERT INTO soul_versions (soul_id, version, parent_version, charter_sha256, preferences, content_sha256, author, reason) VALUES ($1, $2, $3, $4, $5::jsonb, $4, 'owner', 'old')",
                _soul, v, v == 1 ? DBNull.Value : v - 1, sha, $$"""{"note":"{{_canary}}-soul{{v}}"}""");
        }

        var gcs = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var gc = Guid.CreateVersion7();
            gcs.Add(gc);
            await ExecAsync(ds, "INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'test', $2)", gc, Guid.CreateVersion7());
            await ExecAsync(ds, "INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, 1, $3)", gc, Guid.CreateVersion7(), Guid.CreateVersion7());
            await ExecAsync(ds, "INSERT INTO entry_ref (gc_id, seq, ref_kind, ref_id, snapshot) VALUES ($1, 1, 'blob', 'hash-1', $2::jsonb)", gc, $$"""{"mediaType":"image/png","name":"{{_canary}}"}""");
        }

        var task = Guid.CreateVersion7();
        await using (var conn = await ds.OpenConnectionAsync(Ct))
        await using (var tx = await conn.BeginTransactionAsync(Ct))
        {
            await new TaskRepository(ds).InsertAsync(tx,
                new NewTask(task, Guid.CreateVersion7(), "Task", TaskState.InProgress, null, TaskGate.None, gcs[0], null, null), Ct);
            await tx.CommitAsync(Ct);
        }

        for (var i = 0; i < 3; i++)
            await ExecAsync(ds, "INSERT INTO task_events (task_id, kind, actor, payload) VALUES ($1, 'task.transitioned', 'system', $2::jsonb)", task,
                $$"""{"from":"ready","to":"in_progress","reason":"{{_canary}}-event{{i}}","due_at":"2026-12-24T10:00:00+00:00"}""");

        Guid trigger;
        await using (var cmd = ds.CreateCommand("""
            INSERT INTO ryusei_trigger (project_id, created_by, kind, target_agent_ids, purpose, spec, ping_mode, state)
            VALUES ($1, $2, 'timer', $3, 'old', $4::jsonb, 'none', 'active') RETURNING trigger_id
            """))
        {
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue(new[] { Guid.CreateVersion7() });
            cmd.Parameters.AddWithValue($$"""{"note":"{{_canary}}"}""");
            trigger = (Guid)(await cmd.ExecuteScalarAsync(Ct))!;
        }

        var at = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 2; i++)
        {
            await using var cmd = ds.CreateCommand("INSERT INTO ryusei_fire (trigger_id, scheduled_for, outcome, cause) VALUES ($1, $2, 'woke', $3::jsonb) RETURNING fire_id");
            cmd.Parameters.AddWithValue(trigger);
            cmd.Parameters.AddWithValue(at.AddMinutes(i));
            cmd.Parameters.AddWithValue($$"""{"why":"{{_canary}}"}""");
            _fires.Add((Guid)(await cmd.ExecuteScalarAsync(Ct))!);
        }

        for (var i = 0; i < 2; i++)
        {
            var id = Guid.CreateVersion7();
            _approvals.Add(id);
            await using var cmd = ds.CreateCommand("""
                INSERT INTO approval (id, agent_id, session_id, tool, target, args_hash, payload, status, requested_at, expires_at)
                VALUES ($1, 'agent-1', $2, 'tool', $3, $4, $5::jsonb, 'pending', now(), now() + interval '1 day')
                """);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue(_canary + "-target");
            cmd.Parameters.Add(new NpgsqlParameter { Value = new byte[32], NpgsqlDbType = NpgsqlDbType.Bytea });
            cmd.Parameters.AddWithValue($$"""{"args":"{{_canary}}"}""");
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        return (task, gcs);
    }
}
