using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// An agent codes end to end (docs/design/17, "End-to-end coding proof"; docs/design/16, "Process guest"). The real host runs with the coding harness on and
/// the process guest running the real guest agent for the coding agent. The owner assigns a card over the wire; the assignment wakes the agent, and the
/// turn start (not this test) opens its worktree. The model upstream is scripted to call <c>shell</c>, <c>read</c>, <c>patch</c>, <c>run_checks</c> and
/// <c>git_commit</c>; every one runs through the real gate, runner and guest channel. The commit must land on <c>agent/&lt;task&gt;</c> and main must
/// not move. No <see cref="TaskWorkspaceFlow"/> stand-in is involved.
/// </summary>
public sealed class CodingProofTests(CodingEndToEndFixture env) : IClassFixture<CodingEndToEndFixture>
{
    private static readonly Guid _projectId = Guid.Parse("0e2e0000-0000-4000-8000-0000000005a1");
    private static readonly Guid _cardId = Guid.Parse("0e2e0000-0000-4000-8000-0000000005c1");

    private const string _fix =
        "*** Begin Patch\n*** Update File: src/add.sh\n@@\n # add two integers\n-echo $(($1 - $2))\n+echo $(($1 + $2))\n*** End Patch";

    [Fact]
    public async Task A_model_driven_turn_edits_checks_and_commits_in_its_guest_on_its_own_branch()
    {
        env.RequireRunning();
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The process guest runs only on a Linux host (private mount namespace, doc 16).");
        Assert.True(env.Unavailable is null, env.Unavailable);
        var lane = EndToEndFixture.LaneOf("coding");
        var ct = TestContext.Current.CancellationToken;
        var repo = env.Repo!;
        var mainBefore = (await SampleRepo.GitAsync(repo.MainPath, ["rev-parse", "main"], ct)).Trim();

        await using (var seed = env.Db.CreateBatch())
        {
            seed.BatchCommands.Add(new Npgsql.NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, origin_gc_id) VALUES ($1, $2, 'Fix add in the sample repo', 'in_progress', $3)")
            { Parameters = { new() { Value = _cardId }, new() { Value = _projectId }, new() { Value = lane.GcId } } });
            await seed.ExecuteNonQueryAsync(ct);
        }

        var marker = _cardId.ToString("D");
        env.Model.QueueToolCall("shell", """{"argv":["sh","tests/test.sh"]}""", marker);
        env.Model.QueueToolCall("read", """{"path":"src/add.sh"}""", marker);
        env.Model.QueueToolCall("search", """{"pattern":"add","literal":true}""", marker);
        env.Model.QueueToolCall("repo_map", "{}", marker);
        env.Model.QueueToolCall("patch", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["patch_text"] = _fix }), marker);
        env.Model.QueueToolCall("run_checks", "{}", marker);
        env.Model.QueueToolCall("git_commit", """{"subject":"Fix add so it adds"}""", marker);

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-coding", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(180));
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
            for (var i = 0; i < 100 && branch is null; i++)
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

            // The commit: the model's subject, the host-built author, and never a Signed-off-by (a human signs off at merge).
            var message = await SampleRepo.GitAsync(repo.MainPath, ["log", "-1", "--format=%an%n%B", branch], ct);
            Assert.StartsWith("Smoke coding\n", message, StringComparison.Ordinal); // the agent row's own name, no override
            Assert.Contains("Fix add so it adds", message, StringComparison.Ordinal);
            // The credited model comes from the agent's stored model policy (no Coding:Harness:Models entry), with the operator's credit email.
            Assert.Contains("<stub-coder@bazaar.invalid>", message, StringComparison.Ordinal);
            Assert.DoesNotContain("Signed-off-by", message, StringComparison.Ordinal);

            // The trace: every call went through the gate and was recorded; the failing baseline run is a failure, the rest succeeded.
            var calls = new List<string>();
            await using (var cmd = env.Db.CreateCommand("SELECT tool || ':' || status FROM tool_calls ORDER BY started_at"))
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    calls.Add(reader.GetString(0));
                }
            }

            Assert.Equal(["shell:failed", "read:succeeded", "search:succeeded", "repo_map:succeeded", "patch:succeeded", "run_checks:succeeded", "git_commit:succeeded"], calls);

            // The server-owned check run: the build passed, and nothing flagged the change.
            await using (var cmd = env.Db.CreateCommand("SELECT build_exit_code::text || ' ' || cardinality(flags)::text FROM check_runs"))
            {
                Assert.Equal("0 0", await cmd.ExecuteScalarAsync(ct) as string);
            }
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
