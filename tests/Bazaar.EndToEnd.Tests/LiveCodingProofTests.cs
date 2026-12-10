using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The same coding scenario as <see cref="CodingProofTests"/> with a live local model (see <see cref="LiveModelTests"/>); nothing is scripted. Originally: an agent codes end to end (docs/design/17, "End-to-end coding proof"; docs/design/16, "Process guest"). The real host runs with the coding harness on and
/// the process guest running the real guest agent for the coding agent. The owner assigns a card over the wire; the assignment wakes the agent, and the
/// turn start (not this test) opens its worktree. The model upstream is scripted to call <c>shell</c>, <c>read</c>, <c>patch</c>, <c>run_checks</c> and
/// <c>git_commit</c>; every one runs through the real gate, runner and guest channel. The commit must land on <c>agent/&lt;task&gt;</c> and main must
/// not move. No <see cref="TaskWorkspaceFlow"/> stand-in is involved.
/// </summary>
public sealed class LiveCodingProofTests(CodingEndToEndFixture env) : IClassFixture<CodingEndToEndFixture>
{
    private static readonly Guid _projectId = Guid.Parse("0e2e0000-0000-4000-8000-0000000005a1");
    private static readonly Guid _cardId = Guid.Parse("0e2e0000-0000-4000-8000-0000000005c1");

    [Fact]
    public async Task A_live_model_turn_edits_checks_and_commits_in_its_guest_on_its_own_branch()
    {
        env.RequireRunning();
        Assert.SkipUnless(EndToEndFixture.LiveModel is not null, EndToEndFixture.LiveModelSkipReason);
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The process guest runs only on a Linux host (private mount namespace, doc 16).");
        Assert.True(env.Unavailable is null, env.Unavailable);
        var lane = EndToEndFixture.LaneOf("coding");
        var ct = TestContext.Current.CancellationToken;
        var repo = env.Repo!;
        var mainBefore = (await SampleRepo.GitAsync(repo.MainPath, ["rev-parse", "main"], ct)).Trim();

        await using (var seed = env.Db.CreateBatch())
        {
            seed.BatchCommands.Add(new Npgsql.NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, origin_gc_id) VALUES ($1, $2, 'Fix add in the sample repo: src/add.sh subtracts instead of adding. Fix it, run the checks, then commit.', 'in_progress', $3)")
            { Parameters = { new() { Value = _cardId }, new() { Value = _projectId }, new() { Value = lane.GcId } } });
            await seed.ExecuteNonQueryAsync(ct);
        }

        var marker = _cardId.ToString("D");

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-coding", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(60));
        var run = client.RunAsync(cts.Token);
        try
        {
            await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
            // The guest must be open before the agent is woken; the channel directory is empty until the process guest registers it.
            await WaitForGuestAsync(ct);
            var reply = await client.RequestAsync<KanbanAssignRequest, KanbanAssignReply>(
                WireTypes.BoardAssign, new KanbanAssignRequest(_projectId, _cardId, lane.AgentId, 1), cts.Token);
            Assert.Equal(KanbanAssignStatuses.Applied, reply.Status);

            string? branch = null;
            for (var i = 0; i < 3500 && branch is null; i++)
            {
                await Task.Delay(1000, ct);
                var branches = (await SampleRepo.GitAsync(repo.MainPath, ["branch", "--list", "agent/*", "--format=%(refname:short)"], ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var candidate in branches)
                {
                    var ahead = (await SampleRepo.GitAsync(repo.MainPath, ["rev-list", "--count", "main.." + candidate], ct)).Trim();
                    if (ahead != "0")
                    {
                        branch = candidate;
                    }
                }
            }

            Assert.True(branch is not null, await DiagnosticsAsync("No commit landed on an agent/<task> branch.", ct));
            Assert.Contains("$(($1 + $2))", await SampleRepo.GitAsync(repo.MainPath, ["show", branch + ":src/add.sh"], ct), StringComparison.Ordinal);
            Assert.Equal(mainBefore, (await SampleRepo.GitAsync(repo.MainPath, ["rev-parse", "main"], ct)).Trim());
            Assert.Equal("1", (await SampleRepo.GitAsync(repo.MainPath, ["rev-list", "--count", "main.." + branch], ct)).Trim());

            // The turn start opened the worktree: the branch is agent/<task id> and the worktree sits in the agent's work share.
            Assert.Equal("agent/" + _cardId.ToString("N"), branch);
            Assert.Contains(env.WorkRoot, await SampleRepo.GitAsync(repo.MainPath, ["worktree", "list", "--porcelain"], ct), StringComparison.Ordinal);

            // Shape only: a live model chooses its own call order, so the trace is recorded in the report, not pinned.
            await using var cmd = env.Db.CreateCommand("SELECT count(*) FROM check_runs");
            Assert.True((long)(await cmd.ExecuteScalarAsync(ct))! >= 1, "The commit landed without a server-owned check run.");
        }
        finally
        {
            await cts.CancelAsync();
            try
            {
                await run;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task WaitForGuestAsync(CancellationToken ct)
    {
        for (var i = 0; i < 90; i++)
        {
            if (env.Host.Log.Contains("Process guest: VM", StringComparison.Ordinal) && env.Host.Log.Contains("is open", StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(1000, ct);
        }

        Assert.Fail("The process guest never opened.\n" + env.Host.Log);
    }

    private async Task<string> DiagnosticsAsync(string headline, CancellationToken ct)
    {
        var sb = new StringBuilder(headline).AppendLine();
        foreach (var sql in new[]
        {
            "SELECT 'toolcall ' || tool || ' ' || status || ' exit=' || coalesce(exit_code::text,'-') FROM tool_calls ORDER BY started_at",
            "SELECT 'check ' || build_exit_code::text || ' flags=' || cardinality(flags)::text FROM check_runs",
            "SELECT 'task ' || state || ' v' || version FROM tasks",
            "SELECT 'turn ' || status || ' ' || wake_reason FROM turn",
            "SELECT 'step ' || n || ' ' || kind || ' ' || status || ' ' || left(coalesce(response::text, ''), 400) FROM turn_step ORDER BY started_at",
        })
        {
            await using var cmd = env.Db.CreateCommand(sql);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                sb.AppendLine(reader.GetString(0));
            }
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"model calls: {env.Model.Requests.Count}");
        // What the tools answered: the tool messages of the last request that carries the card id.
        var last = env.Model.Requests.LastOrDefault(r => r.LastUserMessage.Contains(_cardId.ToString("D"), StringComparison.Ordinal));
        if (last is not null)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(last.Body);
            foreach (var m in doc.RootElement.GetProperty("messages").EnumerateArray())
            {
                if (m.TryGetProperty("role", out var role) && role.GetString() == "tool")
                {
                    var text = m.GetProperty("content").ToString();
                    sb.AppendLine("tool result: " + (text.Length > 700 ? text[..700] : text));
                }
            }
        }

        var logFile = Path.Combine(Path.GetTempPath(), "bazaar-e2e-coding-host.log");
        await File.WriteAllTextAsync(logFile, env.Host.Log, ct);
        sb.AppendLine("full host log: " + logFile);
        foreach (var line in env.Host.Log.Split('\n').Where(l => !l.StartsWith("info", StringComparison.Ordinal) && !l.Contains("   at ", StringComparison.Ordinal)).TakeLast(60))
        {
            sb.AppendLine(line);
        }

        return sb.ToString();
    }
}
