using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Agents create their own work (docs/design/12, "Agent task creation (intake)" [PROPOSED]). The board is empty and a roadmap objective is active. One agent turn
/// calls <c>kanban.create_task</c> for that objective and hands the card to a second agent; the card becomes Ready, the assignment wakes the
/// second agent, which claims it and then moves it to Review, as in <see cref="BoardTaskTests"/>.
/// </summary>
public sealed class IntakeTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private const string _objective = "roadmap/objectives/ship-notes.md";
    private const string _title = "Write the release notes";

    [Fact]
    public async Task An_agent_turn_creates_a_card_from_an_objective_and_another_agent_claims_and_finishes_it()
    {
        env.RequireRunning();
        var planner = EndToEndFixture.LaneOf("intake-a");
        var worker = EndToEndFixture.LaneOf("intake-b");
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(planner, worker, ct);
        Assert.Equal("0", await ScalarAsync("SELECT count(*)::text FROM tasks WHERE project_id = $1", EndToEndFixture.IntakeProjectId, ct));

        const string plannerMarker = "intake-plan-marker-7f3a";
        env.Model.QueueToolCall(
            "kanban.create_task",
            $$"""{"title":"{{_title}}","objective":"{{_objective}}","assigneeAgentId":"{{worker.AgentId:D}}"}""",
            plannerMarker);

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-intake", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + planner.GcId.ToString("D"), cts.Token);
        var lines = new System.Collections.Concurrent.ConcurrentQueue<WireGcMessage>();
        var reader = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    lines.Enqueue(await client.Messages.ReadAsync(cts.Token));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
        try
        {
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend, new GcSend(planner.GcId, "Plan the board for the active objective. " + plannerMarker, [planner.AgentId], null), cts.Token);

            // The planner's turn creates the card.
            Guid cardId = default;
            for (var i = 0; i < 120 && cardId == default; i++)
            {
                await Task.Delay(500, ct);
                if (await ScalarAsync("SELECT id::text FROM tasks WHERE project_id = $1", EndToEndFixture.IntakeProjectId, ct) is { } id)
                {
                    cardId = Guid.Parse(id);
                }
            }

            Assert.True(cardId != default, await DiagnosticsAsync("The planner never created a card.", ct));

            // The hand to the worker is said in the planner's chat (doc 12, "Visible assignment line"): one line, pinging the worker, with the reason.
            for (var i = 0; i < 40 && !lines.Any(m => m.AuthorId == Guid.Empty && m.Text.Contains(": new card", StringComparison.Ordinal)); i++)
            {
                await Task.Delay(500, ct);
            }

            var assignLine = Assert.Single(lines, m => m.AuthorId == Guid.Empty && m.Text.Contains("assigned \"" + _title + "\" by ", StringComparison.Ordinal));
            Assert.StartsWith("@itk-w", assignLine.Text, StringComparison.Ordinal);
            Assert.Contains(worker.AgentId, assignLine.Mentions);
            Assert.EndsWith(": new card", assignLine.Text, StringComparison.Ordinal);

            // The worker's claim: the card is Ready at version 2 and the assignment makes it 3. Queued by card id, so only the worker's turn takes it.
            env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"in_progress","expectedVersion":3,"reason":"Taking the release notes."}""", cardId.ToString("D"));
            Assert.True(await WaitForStateAsync(cardId, "in_progress", ct) == "in_progress", await DiagnosticsAsync("The worker never claimed the card.", ct));

            Assert.Equal("agent:" + planner.AgentId.ToString("D"), await ScalarAsync("SELECT actor FROM task_events WHERE task_id = $1 AND kind = 'task.created'", cardId, ct));
            Assert.Equal(worker.AgentId.ToString("D"), await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", cardId, ct));
            Assert.Equal(_objective, await ScalarAsync("SELECT ref FROM task_links WHERE task_id = $1 AND kind = 'vault_doc'", cardId, ct));
            Assert.Equal("done", await ScalarAsync("SELECT state FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1", worker.AgentId, ct));

            // The finish, as in BoardTaskTests: the commit link stands in for the work, then the worker's next turn moves the card to Review (version 4 after the claim).
            await using (var link = env.Db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', 'e2e0000000000000000000000000000000000000')"))
            {
                link.Parameters.AddWithValue(cardId);
                await link.ExecuteNonQueryAsync(ct);
            }

            env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"review","expectedVersion":4,"reason":"The release notes are written."}""", "finish-marker-" + cardId.ToString("N"));
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend, new GcSend(worker.GcId, "Finish the card. finish-marker-" + cardId.ToString("N"), [worker.AgentId], null), cts.Token);
            Assert.True(await WaitForStateAsync(cardId, "review", ct) == "review", await DiagnosticsAsync("The worker never moved the card to Review.", ct));
        }
        finally
        {
            await cts.CancelAsync();
            await reader;
            try
            {
                await run;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task<string?> WaitForStateAsync(Guid cardId, string state, CancellationToken ct)
    {
        string? seen = null;
        for (var i = 0; i < 120 && seen != state; i++)
        {
            await Task.Delay(500, ct);
            seen = await ScalarAsync("SELECT state FROM tasks WHERE id = $1", cardId, ct);
        }

        return seen;
    }

    private async Task SeedAsync(EndToEndFixture.Lane planner, EndToEndFixture.Lane worker, CancellationToken ct)
    {
        // Stand-ins (GAPS.md): no wire command grants tools or writes Vault documents yet, so the harness does.
        await using var seed = env.Db.CreateBatch();
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.create_task', 'e2e-harness') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = planner.AgentId } } });
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.transition', 'e2e-harness') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = worker.AgentId } } });
        // The planner may hand the card to the worker only while the worker is a member of the card's origin GC (doc 12, Assign authority).
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = planner.GcId }, new() { Value = worker.AgentId } } });
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', 'itk-w') ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle")
        { Parameters = { new() { Value = worker.AgentId } } });
        seed.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES
              ($1, 'roadmap/phases/p1.md', 'Phase one', 'plan', 'roadmap', '{"kind":"phase","status":"active"}'::jsonb),
              ($1, 'roadmap/objectives/ship-notes.md', 'Ship the release notes', 'plan', 'roadmap', '{"kind":"objective","phase":"p1","status":"active","depends_on":[]}'::jsonb)
            ON CONFLICT DO NOTHING
            """)
        { Parameters = { new() { Value = EndToEndFixture.IntakeVaultId } } });
        await seed.ExecuteNonQueryAsync(ct);
    }

    private async Task<string?> ScalarAsync(string sql, Guid arg, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(arg);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    private async Task<string> DiagnosticsAsync(string headline, CancellationToken ct)
    {
        var sb = new StringBuilder(headline).AppendLine();
        foreach (var sql in new[]
        {
            "SELECT 'inbox ' || kind || ' ' || state FROM inbox_item",
            "SELECT 'task ' || state || ' v' || version FROM tasks",
            "SELECT 'turn ' || status || ' ' || wake_reason FROM turn",
            "SELECT 'step ' || n || ' ' || kind || ' ' || status || ' ' || left(coalesce(response::text, ''), 300) FROM turn_step ORDER BY started_at",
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
        foreach (var line in env.Host.Log.Split('\n').Where(l => !l.StartsWith("info", StringComparison.Ordinal) && !l.Contains("   at ", StringComparison.Ordinal)).TakeLast(40))
        {
            sb.AppendLine(line);
        }

        return sb.ToString();
    }
}
