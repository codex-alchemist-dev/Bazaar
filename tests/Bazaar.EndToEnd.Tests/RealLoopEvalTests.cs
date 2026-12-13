using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The loop evaluation with a real model (docs/design/34 "Live evals" [PROPOSED], docs/design/12 acceptance). A three-agent team (Architect Ada, Engineers Ben and
/// Cleo) shares one project GC. The owner posts the objective and pings Ada; the planning round, dispatch, the coding turns and the shift handover run for
/// <c>BAZAAR_LOOP_MINUTES</c>. Nothing is scripted and little is asserted: the run writes its measurements and the GC transcripts to <c>BAZAAR_LOOP_OUT</c>
/// (default <c>/tmp/loop-out</c>) for reports/loop-real-model-*.md. Skips without <c>BAZAAR_E2E_LIVE_MODEL</c>.
/// </summary>
public sealed class RealLoopEvalTests(RealLoopFixture env) : IClassFixture<RealLoopFixture>
{
    [Fact]
    public async Task The_team_loop_runs_with_a_real_model_and_is_measured()
    {
        env.RequireRunning();
        Assert.SkipUnless(EndToEndFixture.LiveModel is not null, EndToEndFixture.LiveModelSkipReason);
        Assert.True(env.Unavailable is null, env.Unavailable);
        var ct = TestContext.Current.CancellationToken;
        var outDir = Environment.GetEnvironmentVariable("BAZAAR_LOOP_OUT") ?? "/tmp/loop-out";
        Directory.CreateDirectory(outDir);
        var names = new Dictionary<Guid, string> { [EndToEndFixture.OwnerId] = "Dom" };
        for (var i = 0; i < 3; i++) names[EndToEndFixture.LaneOf(RealLoopFixture.LaneNames[i]).AgentId] = RealLoopFixture.Names[i];
        var ada = EndToEndFixture.LaneOf("realloop-a").AgentId;

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-realloop", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        var runLength = TimeSpan.FromMinutes(RealLoopFixture.WindowMinutes + 8);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(runLength + TimeSpan.FromMinutes(5));
        var run = client.RunAsync(cts.Token);
        var transcript = new ConcurrentQueue<string>();
        var subscribed = new HashSet<Guid>();
        var started = DateTimeOffset.UtcNow;
        try
        {
            var reader = Task.Run(async () =>
            {
                await foreach (var m in client.Messages.ReadAllAsync(cts.Token))
                {
                    var who = names.GetValueOrDefault(m.AuthorId, m.AuthorId.ToString("N")[..6]);
                    var mentions = string.Join(" ", m.Mentions.Select(x => "@" + names.GetValueOrDefault(x, x.ToString("N")[..6])));
                    transcript.Enqueue(string.Create(CultureInfo.InvariantCulture, $"[{m.Ts:HH:mm:ss}] gc={m.GcId.ToString("N")[..6]} #{m.N}{(m.Ev > 1 ? "e" + m.Ev : "")} {who}{(string.IsNullOrEmpty(m.AuthorRole) ? "" : " (" + m.AuthorRole + ")")}: {m.Text.ReplaceLineEndings(" ⏎ ")}{(mentions.Length > 0 ? "  [mentions " + mentions + "]" : "")}{(m.ReplyToN is { } r ? " [reply to #" + r + "]" : "")}"));
                }
            }, ct);

            // Subscribe to every GC as it appears (the planning fire opens new ones).
            async Task SubscribeNewAsync()
            {
                await using var cmd = env.Db.CreateCommand("SELECT gc_id FROM gc");
                await using var rd = await cmd.ExecuteReaderAsync(ct);
                var ids = new List<Guid>();
                while (await rd.ReadAsync(ct)) ids.Add(rd.GetGuid(0));
                foreach (var id in ids.Where(subscribed.Add))
                {
                    await client.SubscribeAsync(WireStreams.GcPrefix + id.ToString("D"), cts.Token);
                }
            }

            await SubscribeNewAsync();
            for (var i = 0; i < 90; i++)
            {
                if (env.Host.Log.Contains("Process guest: VM", StringComparison.Ordinal) && Count(env.Host.Log, "is open") >= 2) break;
                await Task.Delay(1000, ct);
            }

            // The owner kicks the project off the way a person would: one chat message in the project GC, pinging the Architect.
            var wait = env.ShiftStart - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend,
                new GcSend(RealLoopFixture.ProjectGcId, "Morning team. Our objective: fix src/add.sh in the sample repo so add 2 3 prints 5, and make the checks pass. Ada, please plan it as cards on the board. Ben and Cleo, pick the cards up and tell us here when they're ready for review.", [ada], null), cts.Token);

            var samples = new StringBuilder("minute,turns_done,turns_running,turns_failed,turns_abandoned,model_ok,model_err,cards_ready,cards_in_progress,cards_review,cards_done,gc_msgs\n");
            var deadline = started + runLength;
            var minute = 0;
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(60), ct);
                minute++;
                await SubscribeNewAsync();
                samples.AppendLine(await SampleAsync(minute, transcript.Count, ct));
                await File.WriteAllTextAsync(Path.Combine(outDir, "transcript.txt"), string.Join('\n', transcript), ct);
                await File.WriteAllTextAsync(Path.Combine(outDir, "samples.csv"), samples.ToString(), ct);
            }

            await File.WriteAllTextAsync(Path.Combine(outDir, "samples.csv"), samples.ToString(), ct);
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(outDir, "transcript.txt"), string.Join('\n', transcript), CancellationToken.None);
            await File.WriteAllTextAsync(Path.Combine(outDir, "summary.txt"), await SummaryAsync(CancellationToken.None), CancellationToken.None);
            await File.WriteAllTextAsync(Path.Combine(outDir, "host.log"), env.Host.Log, CancellationToken.None);
            await cts.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    private static int Count(string text, string needle)
    {
        var n = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    private async Task<string> SampleAsync(int minute, int gcMsgs, CancellationToken ct)
    {
        var t = await TableAsync("SELECT status, count(*)::text FROM turn GROUP BY status", ct);
        var m = await TableAsync("SELECT status, count(*)::text FROM gw_usage GROUP BY status", ct);
        var c = await TableAsync("SELECT state, count(*)::text FROM tasks GROUP BY state", ct);
        string G(Dictionary<string, string> d, string k) => d.GetValueOrDefault(k, "0");
        var err = m.Where(kv => kv.Key != "success").Sum(kv => int.Parse(kv.Value, CultureInfo.InvariantCulture));
        return string.Create(CultureInfo.InvariantCulture, $"{minute},{G(t, "completed")},{G(t, "running")},{G(t, "failed")},{G(t, "abandoned")},{G(m, "success")},{err},{G(c, "ready")},{G(c, "in_progress")},{G(c, "review")},{G(c, "done")},{gcMsgs}");
    }

    private async Task<Dictionary<string, string>> TableAsync(string sql, CancellationToken ct)
    {
        var d = new Dictionary<string, string>();
        try
        {
            await using var cmd = env.Db.CreateCommand(sql);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) d[r.GetString(0)] = r.GetString(1);
        }
        catch (PostgresException) { }
        return d;
    }

    private async Task<string> SummaryAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        foreach (var (title, sql) in new[]
        {
            ("turns by status and wake reason", "SELECT wake_reason || ' ' || status || ' ' || count(*) FROM turn GROUP BY wake_reason, status ORDER BY 1"),
            ("turn duration seconds (completed) by wake reason", "SELECT wake_reason || ' n=' || count(*) || ' avg=' || round(avg(extract(epoch FROM ended_at - started_at))::numeric,1) || ' max=' || round(max(extract(epoch FROM ended_at - started_at))::numeric,1) FROM turn WHERE status='completed' GROUP BY wake_reason"),
            ("turn steps by kind and status", "SELECT kind || ' ' || status || ' ' || count(*) FROM turn_step GROUP BY kind, status ORDER BY 1"),
            ("steps per turn", "SELECT 'turn ' || left(turn_id::text,8) || ' agent=' || (SELECT name FROM agent a WHERE a.agent_id = t.agent_id) || ' ' || status || ' ' || wake_reason || ' steps=' || (SELECT count(*) FROM turn_step s WHERE s.turn_id = t.turn_id) || ' dur_s=' || coalesce(round(extract(epoch FROM ended_at - started_at)::numeric,0)::text,'-') FROM turn t ORDER BY started_at"),
            ("tool calls by tool and status", "SELECT tool || ' ' || status || ' ' || count(*) FROM tool_calls GROUP BY tool, status ORDER BY 1"),
            ("model calls (gw_usage)", "SELECT status || ' ' || coalesce(error_code,'-') || ' n=' || count(*) || ' in=' || sum(input) || ' out=' || sum(output) || ' avg_latency_ms=' || coalesce(round(avg(latency_ms))::text,'-') FROM gw_usage GROUP BY status, error_code"),
            ("guard events", "SELECT kind || ' ' || count(*) FROM guard_event GROUP BY kind"),
            ("cards", "SELECT 'card ' || state || ' v' || version || ' owner=' || coalesce((SELECT name FROM agent a WHERE a.agent_id = tasks.owner_agent_id), '-') || ' title=' || left(title, 90) FROM tasks"),
            ("card events", "SELECT kind || ' ' || count(*) FROM task_events GROUP BY kind ORDER BY 1"),
            ("inbox", "SELECT kind || ' ' || state || ' ' || count(*) FROM inbox_item GROUP BY kind, state ORDER BY 1"),
            ("gc messages by author", "SELECT who || ' ' || count(*) FROM (SELECT coalesce((SELECT name FROM agent a WHERE a.agent_id = m.author_id), 'owner or server') AS who FROM gc_message m) x GROUP BY who"),
            ("agent branches commits", "SELECT 'check_runs ' || count(*) FROM check_runs"),
        })
        {
            sb.AppendLine("== " + title);
            try
            {
                await using var cmd = env.Db.CreateCommand(sql);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) sb.AppendLine(r.GetString(0));
            }
            catch (PostgresException ex) { sb.AppendLine("query failed: " + ex.MessageText); }
        }

        if (env.Repo is { } repo)
        {
            sb.AppendLine("== git branches (ahead of main)");
            try
            {
                sb.AppendLine(await SampleRepo.GitAsync(repo.MainPath, ["branch", "-a", "-v"], ct));
                sb.AppendLine(await SampleRepo.GitAsync(repo.MainPath, ["log", "--all", "--oneline", "--decorate"], ct));
            }
            catch (Exception ex) { sb.AppendLine("git failed: " + ex.Message); }
        }

        return sb.ToString();
    }
}
