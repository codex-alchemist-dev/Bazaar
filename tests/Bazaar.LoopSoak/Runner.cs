using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Npgsql;

namespace Bazaar.LoopSoak;

/// <summary>
/// The run: the scripted model, a sampler that writes one row of board, turn, wake, guard and size counters a minute, and the owner's part of the loop (moves Review cards to
/// Done a few minutes after they arrive, the stand-in for a merged pull request, which a fresh install cannot make). At the end it measures what the loop did against the
/// compressed schedule and writes summary.txt. Nothing here stops when the host restarts or Postgres is killed: queries are retried on the next tick.
/// </summary>
public sealed class Runner(Options o)
{
    private readonly string _out = o.Get("out", "loop-soak-out");
    private readonly int _cycle = o.GetInt("cycle-minutes", 30);
    private readonly int _work = o.GetInt("work-minutes", 20);
    private readonly int _stagger = o.GetInt("stagger-minutes", 5);
    private readonly ConcurrentDictionary<string, int> _acceptOutcomes = new();
    private NpgsqlDataSource _db = null!;
    private Guid _project;

    private static void Log(string line) => Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss} {line}");

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(_out);
        _db = NpgsqlDataSource.Create(o.Require("db") + ";Maximum Pool Size=8;Timeout=5;Command Timeout=20");
        (_project, _) = IntakeFile.Read(o.Require("intake"));
        await using var model = await LoopModel.StartAsync(o.GetInt("model-port", 7391), _db, o);
        var client = new WireClient(
            new WebSocketWireTransportFactory(new Uri(o.Require("ws"))), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "loop-soak", DeviceClass = "headless", ClientBuild = "0.0.0-loop-soak", Credential = o.Require("token") },
            TimeProvider.System);
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(o.GetDouble("minutes", 360)));
        using var hard = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; TryCancel(stop); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryCancel(stop);
        var wire = client.RunAsync(hard.Token);
        Log($"loop soak started: {o.GetDouble("minutes", 360)} minutes, cycle {_cycle}/{_work} min, project {_project:D}");
        var started = DateTimeOffset.UtcNow;
        var sampler = Task.Run(() => SampleLoopAsync(stop.Token));
        var owner = Task.Run(() => OwnerLoopAsync(client, stop.Token));
        await Task.WhenAll(sampler, owner);
        await hard.CancelAsync();
        try { await wire; } catch (OperationCanceledException) { }

        var summary = new StringBuilder();
        summary.AppendLine(CultureInfo.InvariantCulture, $"run: {started:u} for {(DateTimeOffset.UtcNow - started).TotalMinutes:F0} min, cycle {_cycle} min with {_work} min of work, stagger {_stagger} min");
        summary.AppendLine("== model").AppendLine(model.Summary);
        summary.AppendLine("== owner acceptance (Review to Done over the wire)");
        foreach (var (k, v) in _acceptOutcomes.OrderByDescending(x => x.Value))
        {
            summary.AppendLine(CultureInfo.InvariantCulture, $"{v,6}  {k}");
        }

        summary.Append(await FinalReportAsync());
        await File.WriteAllTextAsync(Path.Combine(_out, "summary.txt"), summary.ToString());
        Console.WriteLine(summary);
        await _db.DisposeAsync();
        return 0;
    }

    private static void TryCancel(CancellationTokenSource cts)
    {
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var cmd = _db.CreateCommand(sql);
        return Convert.ToString(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture) ?? "";
    }

    private async Task SampleLoopAsync(CancellationToken ct)
    {
        var csv = Path.Combine(_out, "loop-metrics.csv");
        await File.WriteAllTextAsync(csv, "time,backlog,ready,in_progress,review,done,blocked,turns,turns_running,turns_failed,inbox_pending,inbox_claimed,guard_events,revive_resumes,agents_active,agents_resting,agent_msgs,db_mb\n", CancellationToken.None);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var states = new Dictionary<string, string>();
                await using (var cmd = _db.CreateCommand("SELECT state, count(*) FROM tasks GROUP BY 1"))
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                {
                    while (await r.ReadAsync(ct))
                    {
                        states[r.GetString(0)] = r.GetInt64(1).ToString(CultureInfo.InvariantCulture);
                    }
                }

                string S(string k) => states.TryGetValue(k, out var v) ? v : "0";
                var row = string.Join(',',
                    DateTimeOffset.UtcNow.ToString("u", CultureInfo.InvariantCulture), S("backlog"), S("ready"), S("in_progress"), S("review"), S("done"), S("blocked"),
                    await ScalarAsync("SELECT count(*) FROM turn"), await ScalarAsync("SELECT count(*) FROM turn WHERE status = 'running'"), await ScalarAsync("SELECT count(*) FROM turn WHERE status NOT IN ('running', 'done', 'completed')"),
                    await ScalarAsync("SELECT count(*) FROM inbox_item WHERE state = 'pending'"), await ScalarAsync("SELECT count(*) FROM inbox_item WHERE state = 'claimed'"),
                    await ScalarAsync("SELECT count(*) FROM guard_event"), await ScalarAsync("SELECT count(*) FROM revive_resume"),
                    await ScalarAsync("SELECT count(*) FROM agent WHERE state = 'active'"), await ScalarAsync("SELECT count(*) FROM agent WHERE state = 'resting'"),
                    await ScalarAsync("SELECT count(*) FROM gc_message WHERE author_id IN (SELECT agent_id FROM agent)"), await ScalarAsync("SELECT pg_database_size('postgres') / 1048576"));
                await File.AppendAllTextAsync(csv, row + "\n", CancellationToken.None);
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException or IOException)
            {
                Log("sample failed: " + e.Message);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(60), ct); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>The owner accepts a card a few minutes after it reaches Review, so objectives free up for the next planning round (the stand-in for a merged pull request).</summary>
    private async Task OwnerLoopAsync(WireClient client, CancellationToken ct)
    {
        var after = TimeSpan.FromMinutes(o.GetDouble("accept-after-minutes", 3));
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(45), ct); } catch (OperationCanceledException) { return; }
            if (!client.IsConnected)
            {
                continue;
            }

            try
            {
                var cards = new List<Guid>();
                await using (var cmd = _db.CreateCommand("SELECT id FROM tasks WHERE state = 'review' AND updated_at < now() - $1 * interval '1 second' ORDER BY updated_at LIMIT 5"))
                {
                    cmd.Parameters.AddWithValue((long)after.TotalSeconds);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        cards.Add(r.GetGuid(0));
                    }
                }

                foreach (var card in cards)
                {
                    var reply = await client.RequestAsync<KanbanMoveRequest, KanbanMoveReply>(WireTypes.BoardMove, new KanbanMoveRequest(_project, card, "done", 1), ct);
                    if (reply.Status == KanbanMoveStatuses.Conflict && reply.Revision is { } rev)
                    {
                        reply = await client.RequestAsync<KanbanMoveRequest, KanbanMoveReply>(WireTypes.BoardMove, new KanbanMoveRequest(_project, card, "done", rev), ct);
                    }

                    _acceptOutcomes.AddOrUpdate($"{reply.Status} {reply.Reason}".Trim(), 1, (_, n) => n + 1);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _acceptOutcomes.AddOrUpdate("error " + e.GetType().Name, 1, (_, n) => n + 1);
            }
        }
    }

    private async Task<string> FinalReportAsync()
    {
        var sb = new StringBuilder();
        async Task Section(string title, string sql)
        {
            sb.AppendLine("== " + title);
            try
            {
                await using var cmd = _db.CreateCommand(sql);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    sb.AppendLine(string.Join("  ", Enumerable.Range(0, r.FieldCount).Select(i => Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
                }
            }
            catch (Exception e) when (e is NpgsqlException)
            {
                sb.AppendLine("(" + e.Message + ")");
            }
        }

        await Section("cards by state", "SELECT state, count(*) FROM tasks GROUP BY 1 ORDER BY 2 DESC");
        await Section("cards created, by creator kind", "SELECT split_part(actor, ':', 1), count(*) FROM task_events WHERE kind = 'task.created' GROUP BY 1");
        await Section("card events (kind, count)", "SELECT kind, count(*) FROM task_events GROUP BY 1 ORDER BY 2 DESC");
        await Section("cards that ever reached In progress / Review / Done", "SELECT count(DISTINCT task_id) FILTER (WHERE to_state = 'in_progress'), count(DISTINCT task_id) FILTER (WHERE to_state = 'review'), count(DISTINCT task_id) FILTER (WHERE to_state = 'done') FROM task_events");
        await Section("cards with a commit link", "SELECT count(DISTINCT task_id) FROM task_links WHERE kind ILIKE '%commit%'");
        await Section("revive: resumes, cards revived, cards resumed more than once", "SELECT count(*), count(DISTINCT task_id), count(*) FILTER (WHERE n > 1) FROM revive_resume");
        await Section("cards handed back to Ready from In progress (reassign)", "SELECT count(DISTINCT task_id) FROM task_events WHERE from_state = 'in_progress' AND to_state = 'ready'");
        await Section("planning trigger fires (outcome, count)", "SELECT outcome, count(*) FROM ryusei_fire GROUP BY 1 ORDER BY 2 DESC");
        await Section("turns by status and wake reason", "SELECT status, wake_reason, count(*) FROM turn GROUP BY 1, 2 ORDER BY 3 DESC");
        await Section("guard events (kind, count)", "SELECT kind, count(*) FROM guard_event GROUP BY 1 ORDER BY 2 DESC");
        await Section("psych ward stays (trigger, count)", "SELECT trigger, count(*) FROM ward_stay GROUP BY 1");
        await Section("agent messages with no turn (server-composed handover notes and daily plans)", "SELECT count(*) FROM gc_message WHERE turn_id IS NULL AND author_id IN (SELECT agent_id FROM agent)");
        await Section("inbox items by kind and state", "SELECT kind, state, count(*) FROM inbox_item GROUP BY 1, 2 ORDER BY 3 DESC");
        await Section("agent states", "SELECT name, state FROM agent ORDER BY name");
        await Section("largest tables", "SELECT relname, pg_size_pretty(pg_total_relation_size(oid)) FROM pg_class WHERE relkind = 'r' AND relnamespace = 'public'::regnamespace ORDER BY pg_total_relation_size(oid) DESC LIMIT 8");

        // Turns that began off shift, against the compressed cycle (a turn within 90 s of a window edge is not counted: the scheduler ticks every 30 s and a drain finishes the running turn).
        var names = new List<string>();
        await using (var cmd = _db.CreateCommand("SELECT name FROM agent WHERE name <> 'Claude' ORDER BY name"))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                names.Add(r.GetString(0));
            }
        }

        var offsets = names.Select((n, i) => (n, off: i >= 2 ? _stagger : 0)).ToDictionary(x => x.n, x => x.off);
        int onShift = 0, offShift = 0, ended = 0;
        var offByReason = new Dictionary<string, int>();
        await using (var cmd = _db.CreateCommand("SELECT a.name, t.started_at, t.ended_at, t.wake_reason FROM turn t JOIN agent a ON a.agent_id = t.agent_id WHERE a.name <> 'Claude'"))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                var off = offsets.GetValueOrDefault(r.GetString(0));
                var t = r.GetFieldValue<DateTimeOffset>(1).UtcDateTime;
                bool On(DateTime x) => Seed.OnShift(x.Hour * 60 + x.Minute, _cycle, _work, off);
                if (On(t) || On(t.AddSeconds(-90)) || On(t.AddSeconds(90)))
                {
                    onShift++;
                }
                else
                {
                    offShift++;
                    var reason = r.GetString(3);
                    offByReason[reason] = offByReason.GetValueOrDefault(reason) + 1;
                }

                if (!r.IsDBNull(2))
                {
                    ended++;
                }
            }
        }

        sb.AppendLine("== turns against the compressed schedule");
        sb.AppendLine(CultureInfo.InvariantCulture, $"started on shift: {onShift}, started off shift: {offShift} ({string.Join(", ", offByReason.Select(kv => kv.Key + "=" + kv.Value))}), ended: {ended}");
        return sb.ToString();
    }
}
