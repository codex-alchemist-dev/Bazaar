using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Npgsql;

namespace Bazaar.Soak;

/// <summary>
/// The load: per agent lane three loops run side by side for the whole duration, a mention that must be answered, a board card that is assigned and must reach Review, and an
/// agent-created card (the planner creates it, the worker claims and finishes it). Every probe has a deadline; a probe that misses it is a stall or a lost wake and is written
/// down with the phase it stopped in. A second loop samples the database. Nothing here stops when the host restarts or Postgres is killed: sends are retried and counted.
/// </summary>
public sealed partial class Runner(Options o)
{
    private readonly int _agents = o.GetInt("agents", 6);
    private readonly Guid _owner = Guid.Parse(o.Require("owner"));
    private readonly string _out = o.Get("out", "soak-out");
    private readonly TimeSpan _deadline = TimeSpan.FromSeconds(o.GetInt("probe-timeout-seconds", 300));
    private readonly ConcurrentDictionary<string, TaskCompletionSource<DateTimeOffset>> _replies = new();
    private readonly ConcurrentDictionary<Guid, long> _observedAgentMessages = new();
    private NpgsqlDataSource _db = null!;
    private WireClient _client = null!;
    private SoakModel _model = null!;
    private Ledger _ledger = null!;
    private int _inFlight;

    [GeneratedRegex("soak-[a-z]+:[0-9a-f]{32}")]
    private static partial Regex TokenPattern();

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(_out);
        _ledger = new Ledger(Path.Combine(_out, "probes.jsonl"));
        _db = NpgsqlDataSource.Create(o.Require("db") + ";Maximum Pool Size=12;Timeout=5;Command Timeout=20");
        _model = await SoakModel.StartAsync(
            o.GetInt("model-port", 0),
            new ModelFaults(o.GetDouble("slow-probability", 0.004), TimeSpan.FromSeconds(o.GetInt("slow-seconds", 135)), o.GetDouble("fail-probability", 0.01), TimeSpan.FromMilliseconds(o.GetInt("model-delay-ms", 900))));
        Console.WriteLine($"model {_model.BaseUrl}");
        await File.WriteAllTextAsync(Path.Combine(_out, "model-url"), _model.BaseUrl);
        await Seeder.SeedAsync(_db, _agents, _owner, CancellationToken.None);

        _client = new WireClient(
            new WebSocketWireTransportFactory(new Uri(o.Require("ws"))), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "soak", DeviceClass = "headless", ClientBuild = "0.0.0-soak", Credential = o.Require("token") },
            TimeProvider.System);
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(o.GetDouble("minutes", 120)));
        using var hard = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; TryCancel(stop); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryCancel(stop);
        var run = _client.RunAsync(hard.Token);
        var subscribed = Task.Run(() => SubscribeLoopAsync(hard.Token));
        var reader = Task.Run(() => ReadRepliesAsync(hard.Token));
        var sampler = Task.Run(() => SampleLoopAsync(stop.Token));

        var started = DateTimeOffset.UtcNow;
        Log($"soak started: {_agents} agents, {o.GetDouble("minutes", 120)} minutes");
        var loops = new List<Task>();
        for (var lane = 0; lane < _agents; lane++)
        {
            var l = lane;
            loops.Add(Task.Run(() => MentionLoopAsync(l, stop.Token)));
            loops.Add(Task.Run(() => BoardLoopAsync(l, stop.Token)));
            loops.Add(Task.Run(() => ChainLoopAsync(l, stop.Token)));
        }

        await Task.WhenAll(loops);
        Log($"load stopped after {(DateTimeOffset.UtcNow - started).TotalMinutes:F1} minutes; {Volatile.Read(ref _inFlight)} probes still in flight");
        await sampler;
        await hard.CancelAsync();
        try { await Task.WhenAll(run, subscribed, reader); } catch (OperationCanceledException) { }

        var summary = new StringBuilder();
        summary.AppendLine("== probes").Append(_ledger.Summarize());
        summary.AppendLine("== model").AppendLine(_model.Summary);
        summary.AppendLine("== database at the end").Append(await FinalDatabaseReportAsync());
        await File.WriteAllTextAsync(Path.Combine(_out, "summary.txt"), summary.ToString());
        Console.WriteLine(summary);
        await _model.DisposeAsync();
        await _db.DisposeAsync();
        return _ledger.Results.Any(r => r.Outcome != "ok") ? 1 : 0;
    }

    private static void Log(string line) => Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss} {line}");

    // ---- the wire ----

    /// <summary>Subscribes every lane's chat; a reconnect resubscribes, and a failed subscribe (host down) is retried.</summary>
    private async Task SubscribeLoopAsync(CancellationToken ct)
    {
        var count = -1;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_client.IsConnected && _client.ConnectionCount != count)
                {
                    for (var i = 0; i < _agents; i++)
                    {
                        await _client.SubscribeAsync(WireStreams.GcPrefix + Options.Gc(i).ToString("D"), ct);
                    }

                    count = _client.ConnectionCount;
                    Log($"subscribed {_agents} chats (connection {count})");
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log("subscribe failed: " + e.Message);
            }

            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task ReadRepliesAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var message in _client.Messages.ReadAllAsync(ct))
            {
                if (message.AuthorId == _owner)
                {
                    continue;
                }

                _observedAgentMessages.AddOrUpdate(message.GcId, 1, (_, n) => n + 1);
                foreach (Match m in TokenPattern().Matches(message.Text))
                {
                    if (_replies.TryGetValue(m.Value, out var tcs))
                    {
                        tcs.TrySetResult(DateTimeOffset.UtcNow);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Sends a mention, retrying while the host is down. Returns the retries used and whether it was ever accepted.</summary>
    private async Task<(bool Sent, int Retries)> SendAsync(int lane, string text, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + _deadline;
        for (var retries = 0; DateTimeOffset.UtcNow < until; retries++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                await _client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(Options.Gc(lane), text, [Options.Agent(lane)], null), timeout.Token);
                return (true, retries);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                await Task.Delay(3000, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                return (false, retries);
            }
        }

        return (false, int.MaxValue);
    }

    private async Task<(bool Sent, int Retries)> SendToAgentAsync(int gcLane, int agentLane, string text, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow + _deadline;
        for (var retries = 0; DateTimeOffset.UtcNow < until; retries++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                await _client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(Options.Gc(gcLane), text, [Options.Agent(agentLane)], null), timeout.Token);
                return (true, retries);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                await Task.Delay(3000, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                return (false, retries);
            }
        }

        return (false, int.MaxValue);
    }

    // ---- probes ----

    private static async Task PaceAsync(int seconds, CancellationToken stop)
    {
        var jitter = Random.Shared.Next(seconds / 2, seconds * 3 / 2 + 1);
        try { await Task.Delay(TimeSpan.FromSeconds(jitter), stop); } catch (OperationCanceledException) { }
    }

    private async Task MentionLoopAsync(int lane, CancellationToken stop)
    {
        await Task.Delay(Random.Shared.Next(0, 15000), CancellationToken.None);
        while (!stop.IsCancellationRequested)
        {
            Interlocked.Increment(ref _inFlight);
            try { await MentionAsync(lane); } catch (Exception e) when (e is not OperationCanceledException) { _ledger.Add(new ProbeResult("mention", lane, "-", DateTimeOffset.UtcNow, null, null, 0, "error", e.GetType().Name + ": " + e.Message)); } finally { Interlocked.Decrement(ref _inFlight); }
            await PaceAsync(o.GetInt("mention-seconds", 30), stop);
        }
    }

    private async Task MentionAsync(int lane)
    {
        var id = "soak-m:" + Guid.NewGuid().ToString("N");
        var tcs = _replies[id] = new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t0 = DateTimeOffset.UtcNow;
        var (sent, retries) = await SendAsync(lane, "Quick question for you. " + id, CancellationToken.None);
        if (!sent)
        {
            _replies.TryRemove(id, out _);
            _ledger.Add(new ProbeResult("mention", lane, id, t0, null, null, retries == int.MaxValue ? 0 : retries, "send_failed", "the host never accepted the message"));
            return;
        }

        var ack = (DateTimeOffset.UtcNow - t0).TotalSeconds;
        var answered = false;
        try
        {
            await tcs.Task.WaitAsync(_deadline);
            answered = true;
        }
        catch (TimeoutException)
        {
        }

        _replies.TryRemove(id, out _);
        if (answered)
        {
            _ledger.Add(new ProbeResult("mention", lane, id, t0, ack, (tcs.Task.Result - t0).TotalSeconds, retries, "ok", ""));
        }
        else
        {
            _ledger.Add(new ProbeResult("mention", lane, id, t0, ack, null, retries, "timeout", "accepted, but the agent never answered (lost wake or abandoned turn)"));
        }
    }

    private async Task BoardLoopAsync(int lane, CancellationToken stop)
    {
        await Task.Delay(Random.Shared.Next(0, 30000), CancellationToken.None);
        while (!stop.IsCancellationRequested)
        {
            Interlocked.Increment(ref _inFlight);
            try { await BoardAsync(lane); } catch (Exception e) when (e is not OperationCanceledException) { _ledger.Add(new ProbeResult("board", lane, "-", DateTimeOffset.UtcNow, null, null, 0, "error", e.GetType().Name + ": " + e.Message)); } finally { Interlocked.Decrement(ref _inFlight); }
            await PaceAsync(o.GetInt("board-seconds", 90), stop);
        }
    }

    /// <summary>The owner assigns an in-progress card with a commit link; the agent's turn must move it to Review (the end-to-end BoardTaskTests flow).</summary>
    private async Task BoardAsync(int lane)
    {
        var card = Guid.NewGuid();
        var id = "card:" + card.ToString("N");
        var t0 = DateTimeOffset.UtcNow;
        if (!await TrySeedCardAsync(card, Options.BoardProjectId, "Soak board card " + card.ToString("N"), "in_progress", Options.Gc(lane), withCommitLink: true))
        {
            _ledger.Add(new ProbeResult("board", lane, id, t0, null, null, 0, "send_failed", "could not write the card (database down)"));
            return;
        }

        _model.Script(card.ToString("D"), "kanban.transition", $$"""{"taskId":"{{card:D}}","to":"review","expectedVersion":2,"reason":"Done."}""");
        var assigned = false;
        var retries = 0;
        for (; DateTimeOffset.UtcNow - t0 < _deadline && !assigned; retries++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var reply = await _client.RequestAsync<KanbanAssignRequest, KanbanAssignReply>(
                    WireTypes.BoardAssign, new KanbanAssignRequest(Options.BoardProjectId, card, Options.Agent(lane), 1), timeout.Token);
                assigned = reply.Status == KanbanAssignStatuses.Applied;
                if (!assigned)
                {
                    _ledger.Add(new ProbeResult("board", lane, id, t0, null, null, retries, "failed", "assign answered " + reply.Status));
                    return;
                }
            }
            catch (Exception)
            {
                await Task.Delay(3000);
            }
        }

        if (!assigned)
        {
            _ledger.Add(new ProbeResult("board", lane, id, t0, null, null, retries, "send_failed", "the host never accepted the assignment"));
            return;
        }

        var ack = (DateTimeOffset.UtcNow - t0).TotalSeconds;
        var state = await WaitForStateAsync(card, "review");
        _ledger.Add(state == "review"
            ? new ProbeResult("board", lane, id, t0, ack, (DateTimeOffset.UtcNow - t0).TotalSeconds, retries, "ok", "")
            : new ProbeResult("board", lane, id, t0, ack, null, retries, "timeout", "assigned, card stuck in " + (state ?? "unknown") + "; " + await InboxFactAsync(card)));
    }

    private async Task ChainLoopAsync(int lane, CancellationToken stop)
    {
        await Task.Delay(Random.Shared.Next(0, 60000), CancellationToken.None);
        while (!stop.IsCancellationRequested)
        {
            Interlocked.Increment(ref _inFlight);
            try { await ChainAsync(lane); } catch (Exception e) when (e is not OperationCanceledException) { _ledger.Add(new ProbeResult("chain", lane, "-", DateTimeOffset.UtcNow, null, null, 0, "error", e.GetType().Name + ": " + e.Message)); } finally { Interlocked.Decrement(ref _inFlight); }
            await PaceAsync(o.GetInt("chain-seconds", 180), stop);
        }
    }

    /// <summary>An agent creates a card from a roadmap objective and hands it to the next agent, which claims it; then the owner asks it to finish and it moves the card to Review.</summary>
    private async Task ChainAsync(int planner)
    {
        var worker = (planner + 1) % _agents;
        var n = Guid.NewGuid().ToString("N");
        var id = "chain:" + n;
        var title = "Soak card " + n;
        var objective = $"roadmap/objectives/soak-{n}.md";
        var t0 = DateTimeOffset.UtcNow;
        try
        {
            await using var cmd = _db.CreateCommand("INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES ($1, $2, $3, 'plan', 'roadmap', '{\"kind\":\"objective\",\"phase\":\"soak\",\"status\":\"active\",\"depends_on\":[]}'::jsonb) ON CONFLICT DO NOTHING");
            cmd.Parameters.AddWithValue(Options.IntakeVaultId);
            cmd.Parameters.AddWithValue(objective);
            cmd.Parameters.AddWithValue(title);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (NpgsqlException)
        {
            _ledger.Add(new ProbeResult("chain", planner, id, t0, null, null, 0, "send_failed", "could not write the objective (database down)"));
            return;
        }

        var plan = "soak-plan:" + n;
        _model.Script(plan, "kanban.create_task", $$"""{"title":"{{title}}","objective":"{{objective}}","assigneeAgentId":"{{Options.Agent(worker):D}}"}""");
        // The claim is keyed by the title and looks the card up when the assignment wake's model call arrives, so the wake cannot beat its own scripted call.
        _model.ScriptLater(title, "kanban.transition", async () =>
            await ScalarAsync("SELECT id::text FROM tasks WHERE project_id = $1 AND title = $2", Options.IntakeProjectId, title) is { } found
                ? $$"""{"taskId":"{{found}}","to":"in_progress","expectedVersion":3,"reason":"Taking the card."}"""
                : null);
        var (sent, retries) = await SendToAgentAsync(planner, planner, "Plan the board for the active objective. " + plan, CancellationToken.None);
        if (!sent)
        {
            _ledger.Add(new ProbeResult("chain", planner, id, t0, null, null, 0, "send_failed", "the host never accepted the planning message"));
            return;
        }

        var ack = (DateTimeOffset.UtcNow - t0).TotalSeconds;
        var phase = "create";
        Guid cardId = default;
        var until = t0 + _deadline * 3;
        while (DateTimeOffset.UtcNow < until && cardId == default)
        {
            await Task.Delay(2000);
            if (await ScalarAsync("SELECT id::text FROM tasks WHERE project_id = $1 AND title = $2", Options.IntakeProjectId, title) is { } found)
            {
                cardId = Guid.Parse(found);
            }
        }

        if (cardId == default)
        {
            _ledger.Add(new ProbeResult("chain", planner, id, t0, ack, null, retries, "timeout", "the planner never created the card"));
            return;
        }

        // Ready is version 2, the assignment makes it 3 (doc 12), as in the end-to-end IntakeTests.
        phase = "claim";
        if (await WaitForStateAsync(cardId, "in_progress") != "in_progress")
        {
            _ledger.Add(new ProbeResult("chain", planner, id, t0, ack, null, retries, "timeout", "created, never claimed: " + await InboxFactAsync(cardId)));
            return;
        }

        phase = "finish";
        await using (var link = _db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', 'e2e0000000000000000000000000000000000000')"))
        {
            link.Parameters.AddWithValue(cardId);
            try { await link.ExecuteNonQueryAsync(); }
            catch (NpgsqlException) { _ledger.Add(new ProbeResult("chain", planner, id, t0, ack, null, retries, "send_failed", "could not write the commit link (database down)")); return; }
        }

        var finish = "soak-fin:" + n;
        _model.Script(finish, "kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"review","expectedVersion":4,"reason":"Written."}""");
        var (sent2, retries2) = await SendToAgentAsync(planner, worker, "Finish the card. " + finish, CancellationToken.None);
        if (!sent2)
        {
            _ledger.Add(new ProbeResult("chain", planner, id, t0, ack, null, retries, "send_failed", "the host never accepted the finish message"));
            return;
        }

        var state = await WaitForStateAsync(cardId, "review");
        _ledger.Add(state == "review"
            ? new ProbeResult("chain", planner, id, t0, ack, (DateTimeOffset.UtcNow - t0).TotalSeconds, retries + retries2, "ok", "")
            : new ProbeResult("chain", planner, id, t0, ack, null, retries + retries2, "timeout", $"stopped in phase {phase}, card in {state ?? "unknown"}"));
    }

    // ---- the database, read with a trust connection; a failed query is "unknown", never an exception ----

    private async Task<bool> TrySeedCardAsync(Guid card, Guid project, string title, string state, Guid originGc, bool withCommitLink)
    {
        try
        {
            await using var batch = _db.CreateBatch();
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, origin_gc_id) VALUES ($1, $2, $3, $4, $5)")
            { Parameters = { new() { Value = card }, new() { Value = project }, new() { Value = title }, new() { Value = state }, new() { Value = originGc } } });
            if (withCommitLink)
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', 'e2e0000000000000000000000000000000000000')")
                { Parameters = { new() { Value = card } } });
            }

            await batch.ExecuteNonQueryAsync();
            return true;
        }
        catch (NpgsqlException)
        {
            return false;
        }
    }

    private async Task<string?> ScalarAsync(string sql, params object[] args)
    {
        try
        {
            await using var cmd = _db.CreateCommand(sql);
            foreach (var a in args)
            {
                cmd.Parameters.AddWithValue(a);
            }

            return await cmd.ExecuteScalarAsync() is { } value and not DBNull ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }
        catch (NpgsqlException)
        {
            return null;
        }
    }

    private async Task<string?> WaitForStateAsync(Guid card, string state)
    {
        string? seen = null;
        var until = DateTimeOffset.UtcNow + _deadline;
        while (DateTimeOffset.UtcNow < until)
        {
            seen = await ScalarAsync("SELECT state FROM tasks WHERE id = $1", card) ?? seen;
            if (seen == state)
            {
                return seen;
            }

            await Task.Delay(2000);
        }

        return seen;
    }

    private async Task<string> InboxFactAsync(Guid card) =>
        "inbox: " + (await ScalarAsync("SELECT string_agg(kind || ' ' || state, ', ') FROM inbox_item WHERE source_ref LIKE 'kanban:assign:' || $1::text || ':%'", card) ?? "none");

    // ---- samples ----

    private async Task SampleLoopAsync(CancellationToken stop)
    {
        var path = Path.Combine(_out, "db-metrics.csv");
        await File.WriteAllTextAsync(path, "time,pg_connections,host_connections,db_bytes,turns_by_status,inbox_by_state,tasks_by_state,gc_events,audit_rows,model_requests\n", CancellationToken.None);
        var every = TimeSpan.FromSeconds(o.GetInt("sample-seconds", 30));
        while (!stop.IsCancellationRequested)
        {
            var row = new[]
            {
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                await ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = 'postgres'") ?? "",
                await ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE usename = 'bazaar_host'") ?? "",
                await ScalarAsync("SELECT pg_database_size('postgres')") ?? "",
                await ScalarAsync("SELECT string_agg(status || '=' || n, ' ') FROM (SELECT status, count(*) n FROM turn GROUP BY 1 ORDER BY 1) t") ?? "",
                await ScalarAsync("SELECT string_agg(state || '=' || n, ' ') FROM (SELECT state, count(*) n FROM inbox_item GROUP BY 1 ORDER BY 1) t") ?? "",
                await ScalarAsync("SELECT string_agg(state || '=' || n, ' ') FROM (SELECT state, count(*) n FROM tasks GROUP BY 1 ORDER BY 1) t") ?? "",
                await ScalarAsync("SELECT count(*) FROM gc_event") ?? "",
                await ScalarAsync("SELECT count(*) FROM audit_log") ?? "",
                _model.Summary.Split(' ')[0].Replace("requests=", string.Empty, StringComparison.Ordinal),
            };
            await File.AppendAllTextAsync(path, string.Join(',', row.Select(c => '"' + c + '"')) + "\n", CancellationToken.None);
            try { await Task.Delay(every, stop); } catch (OperationCanceledException) { }
        }
    }

    private async Task<string> FinalDatabaseReportAsync()
    {
        var sb = new StringBuilder();
        foreach (var (label, sql) in new[]
        {
            ("turns by status", "SELECT string_agg(status || '=' || n, ', ') FROM (SELECT status, count(*) n FROM turn GROUP BY 1 ORDER BY 1) t"),
            ("turns by wake reason and status", "SELECT string_agg(wake_reason || '/' || status || '=' || n, ', ') FROM (SELECT wake_reason, status, count(*) n FROM turn GROUP BY 1, 2 ORDER BY 1, 2) t"),
            ("inbox by kind and state", "SELECT string_agg(kind || '/' || state || '=' || n, ', ') FROM (SELECT kind, state, count(*) n FROM inbox_item GROUP BY 1, 2 ORDER BY 1, 2) t"),
            ("turns still running after 10 minutes (stuck or orphaned)", "SELECT count(*) FROM turn WHERE status = 'running' AND started_at < now() - interval '10 minutes'"),
            ("inbox items claimed for more than 10 minutes (stuck)", "SELECT count(*) FROM inbox_item WHERE state = 'claimed' AND claimed_at < now() - interval '10 minutes'"),
            ("inbox items not done after 10 minutes, other than digests (digests wait for their cadence)", "SELECT count(*) FROM inbox_item WHERE state <> 'done' AND kind <> 'gc_digest' AND created_at < now() - interval '10 minutes'"),
            ("agent leases still held at the end", "SELECT count(*) FROM agent_lease"),
            ("cards by state", "SELECT string_agg(state || '=' || n, ', ') FROM (SELECT state, count(*) n FROM tasks GROUP BY 1 ORDER BY 1) t"),
            ("gc events", "SELECT count(*) FROM gc_event"),
            ("audit rows", "SELECT count(*) FROM audit_log"),
        })
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"{label}: {await ScalarAsync(sql) ?? "(query failed)"}");
        }

        // Agent messages the server wrote against what the client saw: a gap is a delivery the stream lost.
        foreach (var lane in Enumerable.Range(0, _agents))
        {
            var written = await ScalarAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", Options.Gc(lane), Options.Agent(lane));
            _observedAgentMessages.TryGetValue(Options.Gc(lane), out var seen);
            sb.AppendLine(CultureInfo.InvariantCulture, $"lane {lane}: agent messages in the log (own agent) {written ?? "?"}, agent messages the client saw in that chat {seen}");
        }

        return sb.ToString();
    }

    private static void TryCancel(CancellationTokenSource source)
    {
        try { source.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
