using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Dispatch of unassigned Ready cards (docs/design/12, "Dispatch of unassigned Ready cards" [PROPOSED]). An unassigned Ready card sits on the board with two eligible
/// idle agents in its chat. The dispatch pass offers it to exactly one of them by a system assignment; the assignment wakes that agent, which claims the card and
/// moves it to Review, as in <see cref="BoardTaskTests"/>. The other agent never gets an assignment, so there is one claimant.
/// </summary>
public sealed class DispatchTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    [Fact]
    public async Task An_unassigned_ready_card_is_claimed_by_exactly_one_eligible_idle_agent_and_completes_the_board_flow()
    {
        env.RequireRunning();
        var a = EndToEndFixture.LaneOf("dispatch-a");
        var b = EndToEndFixture.LaneOf("dispatch-b");
        var ct = TestContext.Current.CancellationToken;
        var cardId = Guid.NewGuid();

        // Stand-ins (GAPS.md): no wire command grants tools, so the harness does; the second agent joins the first agent's chat, the card's origin GC.
        await using (var seed = env.Db.CreateBatch())
        {
            foreach (var agent in new[] { a.AgentId, b.AgentId })
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.transition', 'e2e-harness') ON CONFLICT DO NOTHING")
                { Parameters = { new() { Value = agent } } });
            }

            // The line pings by handle, as it does on a real install: the harness has none, so it seeds them.
            foreach (var (agent, handle) in new[] { (a.AgentId, "dsp-a"), (b.AgentId, "dsp-b") })
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle")
                { Parameters = { new() { Value = agent }, new() { Value = handle } } });
            }

            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = a.GcId }, new() { Value = b.AgentId } } });
            await seed.ExecuteNonQueryAsync(ct);
        }

        // The claim is queued by card id before the card exists, so whichever agent is offered it finds the call waiting. Ready at version 2; the assign makes it 3.
        env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"in_progress","expectedVersion":3,"reason":"Taking the card."}""", cardId.ToString("D"));

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-dispatch", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        // Owner ruling 2026-12-12 (GCs are visual): the offer must be said in the card's chat, so read that chat over the wire.
        await client.SubscribeAsync(WireStreams.GcPrefix + a.GcId.ToString("D"), cts.Token);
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
            await using (var card = env.Db.CreateCommand(
                "INSERT INTO tasks (id, project_id, title, state, origin_gc_id, version) VALUES ($1, $2, 'Dispatch me', 'ready', $3, 2)"))
            {
                card.Parameters.AddWithValue(cardId);
                card.Parameters.AddWithValue(EndToEndFixture.DispatchProjectId);
                card.Parameters.AddWithValue(a.GcId);
                await card.ExecuteNonQueryAsync(ct);
            }

            Assert.True(await WaitForStateAsync(cardId, "in_progress", ct) == "in_progress", await DiagnosticsAsync("Nobody claimed the dispatched card.", ct));

            var owner = Guid.Parse((await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", cardId, ct))!);
            Assert.Contains(owner, new[] { a.AgentId, b.AgentId });
            var other = owner == a.AgentId ? b.AgentId : a.AgentId;

            // One offer, one claimant: a single assignment wake across both agents, and a single start.
            var offers = await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND source_ref LIKE 'kanban:assign:' || $1::text || ':%'", cardId, ct);
            Assert.True(offers == "1", await DiagnosticsAsync("Expected one assignment wake, saw " + offers, ct));
            Assert.Equal("0", await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1", other, ct));
            Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM task_events WHERE task_id = $1 AND kind = 'task.transitioned'", cardId, ct));

            // The offer is a visible line in the card's chat: exactly one, from the system, pinging the claimant, naming the card and why.
            var offerLine = Assert.Single(lines, m => m.AuthorId == Guid.Empty && m.Text.Contains("assigned \"Dispatch me\" by the system: offered: Ready with no owner", StringComparison.Ordinal));
            Assert.StartsWith("@dsp-", offerLine.Text, StringComparison.Ordinal);
            Assert.Contains(offerLine.Mentions, id => id == owner);

            // The finish, as in IntakeTests: a commit link stands in for the work, then the owner's next turn moves the card to Review (version 4 after the claim).
            await using (var link = env.Db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', 'e2e0000000000000000000000000000000000001')"))
            {
                link.Parameters.AddWithValue(cardId);
                await link.ExecuteNonQueryAsync(ct);
            }

            var marker = "dispatch-finish-" + cardId.ToString("N");
            env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"review","expectedVersion":4,"reason":"Done."}""", marker);
            await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(a.GcId, "Finish the card. " + marker, [owner], null), cts.Token);
            Assert.True(await WaitForStateAsync(cardId, "review", ct) == "review", await DiagnosticsAsync("The claimant never moved the card to Review.", ct));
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
            "SELECT 'inbox ' || kind || ' ' || state || ' ' || agent_id || ' ' || coalesce(source_ref, '-') FROM inbox_item",
            "SELECT 'task ' || state || ' v' || version || ' ' || coalesce(owner_agent_id::text, '-') FROM tasks",
            "SELECT 'turn ' || status || ' ' || wake_reason FROM turn",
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
