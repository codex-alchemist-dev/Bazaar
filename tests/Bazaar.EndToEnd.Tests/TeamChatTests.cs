using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Agents talk in a GC like developers (docs/design/93, section 10 [PROPOSED]): ping, message, attach. Three agents, a scripted model, a real host.
/// The owner gives the planner an objective; the planner starts a GC with two engineers (<c>gc.start</c>), creates two cards there and hands one to
/// each (<c>kanban.hand_off</c>); each engineer answers in the GC, claims its own card and moves it to Review. The test asserts the messages: who
/// pinged whom, with what attached, and who answered, not only the board.
/// </summary>
public sealed class TeamChatTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private const string _objective = "roadmap/objectives/ship-notes.md";
    private const string _chatTitle = "Ship the release notes";

    [Fact]
    public async Task A_planner_starts_a_chat_splits_the_work_in_it_and_two_engineers_answer_claim_and_finish()
    {
        env.RequireRunning();
        var planner = EndToEndFixture.LaneOf("team-a");
        var bea = EndToEndFixture.LaneOf("team-b");
        var cy = EndToEndFixture.LaneOf("team-c");
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(planner, bea, cy, ct);

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-teamchat", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(400));
        var run = client.RunAsync(cts.Token);
        try
        {
            // 1. The owner hands the planner the objective in the planner's own chat. The planner opens a new chat with both engineers.
            const string openMarker = "team-open-marker-3c1d";
            // The stub echoes the last line it was given, and the line holds @mentions, so an unscripted engineer would ping its teammate back and the loop guard would
            // rightly stop them. These replies are what the engineers say: a short answer in the chat with no ping.
            env.Model.AddScript(openMarker, "Got it. I will wait for my card and start when it lands here.");
            env.Model.AddScript("handoff-note-one-5b2e", "Thanks, I have the changelog card and I am starting on it.");
            env.Model.AddScript("handoff-note-two-5b2e", "Thanks, I have the install notes card and I am checking the steps.");
            env.Model.QueueToolCall(
                "gc.start",
                $$"""{"title":"{{_chatTitle}}","message":"Let us split the release notes work. I will make the cards here. {{openMarker}}","memberAgentIds":["{{bea.AgentId:D}}","{{cy.AgentId:D}}"],"objective":"{{_objective}}"}""",
                "plan-marker-3c1d");
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend, new GcSend(planner.GcId, "Get the team on the active objective. plan-marker-3c1d", [planner.AgentId], null), cts.Token);

            Guid chat = default;
            for (var i = 0; i < 120 && chat == default; i++)
            {
                await Task.Delay(500, ct);
                if (await ScalarAsync("SELECT gc_id::text FROM gc WHERE title = $1 AND type_key = 'project'", _chatTitle, ct) is { } id)
                {
                    chat = Guid.Parse(id);
                }
            }

            Assert.True(chat != default, await DiagnosticsAsync("The planner never started the chat.", ct));

            // The chat is owner-visible and is about the objective.
            var members = await ColumnAsync("SELECT principal_id::text FROM gc_member WHERE gc_id = $1", chat, ct);
            Assert.Equal(
                new[] { EndToEndFixture.OwnerId, planner.AgentId, bea.AgentId, cy.AgentId }.Select(g => g.ToString("D")).Order(StringComparer.Ordinal),
                members.Order(StringComparer.Ordinal));

            // The opening line is a message by the planner that pings both engineers and has the objective attached.
            // The chat exists a moment before its first message, and the attachments are written just after it, so wait for both.
            Assert.True(
                await WaitForAsync(async () => await MessageSeqAsync(chat, planner.AgentId, 1, ct) > 0 && (await ColumnAsync("SELECT ref_id FROM entry_ref WHERE gc_id = $1", chat, ct)).Count > 0, TimeSpan.FromSeconds(30), ct),
                await DiagnosticsAsync("The planner's opening message or its attachment is missing.", ct));
            var open = await MessageSeqAsync(chat, planner.AgentId, 1, ct);
            Assert.True(open > 0, await DiagnosticsAsync("The planner's opening message is missing.", ct));
            Assert.Equal(
                new[] { bea.AgentId, cy.AgentId }.Select(g => g.ToString("D")).Order(StringComparer.Ordinal),
                (await ColumnAsync("SELECT target_principal_id::text FROM gc_mention WHERE gc_id = $1 AND seq = " + open, chat, ct)).Order(StringComparer.Ordinal));
            Assert.Equal(["vault_doc:" + _objective], await ColumnAsync("SELECT ref_kind || ':' || ref_id FROM entry_ref WHERE gc_id = $1 AND seq = " + open, chat, ct));

            // The same attachment comes back on the wire read (wire 1.6, doc 02 "Message references on the wire"), keyed by the message.
            var page = await client.RequestAsync<GcHistory, GcPage>(WireTypes.GcHistory, new GcHistory(chat, open + 100, 50), cts.Token);
            var attached = Assert.Single(Assert.Single(page.Items, m => m.N == open).Refs!);
            Assert.Equal(("vault_doc", _objective), (attached.Kind, attached.Id));

            // 2. Both engineers answer the ping in the chat, each with its own message.
            Assert.True(
                await WaitForAsync(async () => await MessageSeqAsync(chat, bea.AgentId, open + 1, ct) > 0 && await MessageSeqAsync(chat, cy.AgentId, open + 1, ct) > 0, TimeSpan.FromSeconds(90), ct),
                await DiagnosticsAsync("The engineers did not answer the opening ping in the chat.", ct));

            // 3. The planner makes two cards in the chat (one tool call per turn, so one owner line each) and hands one to each engineer.
            var card1 = await CreateCardAsync(client, planner, chat, "Write the changelog", "plan-card-one-5b2e", cts.Token, ct);
            var card2 = await CreateCardAsync(client, planner, chat, "Check the install notes", "plan-card-two-5b2e", cts.Token, ct);
            foreach (var (card, engineer, text, marker, note) in new[]
            {
                (card1, bea.AgentId, "changelog", "handoff-one-5b2e", "Card one is yours, handoff-note-one-5b2e: the changelog draft is in the notes folder."),
                (card2, cy.AgentId, "install", "handoff-two-5b2e", "Card two is yours, handoff-note-two-5b2e: please check the install steps."),
            })
            {
                // One at a time: a wake takes every pending line in one turn, and a turn makes one scripted tool call.
                await HandOffAsync(client, planner, chat, card, engineer, marker, note, cts.Token);
                Assert.True(
                    await WaitForAsync(async () => await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", card, ct) == engineer.ToString("D"), TimeSpan.FromSeconds(90), ct),
                    await DiagnosticsAsync("The card was not handed over: " + text, ct));

                // The hand-off is a message by the planner that pings the engineer and has the card attached.
                var seq = await ScalarAsync("SELECT seq::text FROM entry_ref WHERE gc_id = $1 AND ref_kind = 'task' AND ref_id = $2", chat, card.ToString("D"), ct);
                Assert.NotNull(seq);
                Assert.Equal(planner.AgentId.ToString("D"), await ScalarAsync("SELECT author_id::text FROM gc_message WHERE gc_id = $1 AND first_seq = " + seq, chat, ct));
                Assert.Equal([engineer.ToString("D")], await ColumnAsync("SELECT target_principal_id::text FROM gc_mention WHERE gc_id = $1 AND seq = " + seq, chat, ct));

                // One line only: the hand-off message is the visible line, so the assignment adds no second system ping of the engineer (doc 12, "Visible assignment line").
                Assert.Equal("0", await ScalarAsync(
                    "SELECT count(*)::text FROM gc_message m JOIN gc_mention x ON x.gc_id = m.gc_id AND x.seq = m.first_seq WHERE m.gc_id = $1 AND m.author_id = '00000000-0000-0000-0000-000000000000' AND x.target_principal_id = '" + engineer.ToString("D") + "'",
                    chat, ct));

                // The engineer answers after it, in the same chat.
                Assert.True(
                    await WaitForAsync(async () => await MessageSeqAsync(chat, engineer, long.Parse(seq!, CultureInfo.InvariantCulture) + 1, ct) > 0, TimeSpan.FromSeconds(90), ct),
                    await DiagnosticsAsync("The engineer did not answer the hand-off in the chat: " + text, ct));
            }

            // 4. Each engineer claims its own card, then finishes it, when the owner asks in the chat.
            foreach (var (card, engineer) in new[] { (card1, bea.AgentId), (card2, cy.AgentId) })
            {
                var claim = "claim-" + card.ToString("N");
                env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{card:D}}","to":"in_progress","expectedVersion":3,"reason":"Taking it."}""", claim);
                await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(chat, "Please start on your card. " + claim, [engineer], null), cts.Token);
                Assert.True(await WaitForStateAsync(card, "in_progress", ct) == "in_progress", await DiagnosticsAsync("The engineer never claimed the card.", ct));
                await using (var link = env.Db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', $2)"))
                {
                    link.Parameters.AddWithValue(card);
                    link.Parameters.AddWithValue("e2e" + card.ToString("N") + "00000");
                    await link.ExecuteNonQueryAsync(ct);
                }

                var marker = "finish-" + card.ToString("N");
                env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{card:D}}","to":"review","expectedVersion":4,"reason":"Done, ready for review."}""", marker);
                await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(chat, "Finish the card. " + marker, [engineer], null), cts.Token);
                Assert.True(await WaitForStateAsync(card, "review", ct) == "review", await DiagnosticsAsync("The engineer never moved the card to Review.", ct));
            }

            Assert.Equal(bea.AgentId.ToString("D"), await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", card1, ct));
            Assert.Equal(cy.AgentId.ToString("D"), await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", card2, ct));
            Assert.Equal(planner.AgentId.ToString("D"), (await ScalarAsync("SELECT substring(actor from 7) FROM task_events WHERE task_id = $1 AND kind = 'task.created'", card1, ct)));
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

    private async Task<Guid> CreateCardAsync(WireClient client, EndToEndFixture.Lane planner, Guid chat, string title, string marker, CancellationToken wire, CancellationToken ct)
    {
        env.Model.QueueToolCall("kanban.create_task", $$"""{"title":"{{title}}","objective":"{{_objective}}"}""", marker);
        await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(chat, "Make a card for this. " + marker, [planner.AgentId], null), wire);
        Guid id = default;
        for (var i = 0; i < 120 && id == default; i++)
        {
            await Task.Delay(500, ct);
            if (await ScalarAsync("SELECT id::text FROM tasks WHERE title = $1", title, ct) is { } s)
            {
                id = Guid.Parse(s);
            }
        }

        Assert.True(id != default, await DiagnosticsAsync("The planner never created the card " + title, ct));
        return id;
    }

    private async Task HandOffAsync(WireClient client, EndToEndFixture.Lane planner, Guid chat, Guid card, Guid to, string marker, string note, CancellationToken wire)
    {
        env.Model.QueueToolCall("kanban.hand_off", $$"""{"taskId":"{{card:D}}","toAgentId":"{{to:D}}","message":"{{note}}"}""", marker);
        await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(chat, "Hand the card over. " + marker, [planner.AgentId], null), wire);
    }

    private async Task<long> MessageSeqAsync(Guid chat, Guid author, long fromSeq, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand("SELECT coalesce(min(first_seq), 0) FROM gc_message WHERE gc_id = $1 AND author_id = $2 AND first_seq >= $3");
        cmd.Parameters.AddWithValue(chat);
        cmd.Parameters.AddWithValue(author);
        cmd.Parameters.AddWithValue(fromSeq);
        return (long)(await cmd.ExecuteScalarAsync(ct) ?? 0L);
    }

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken ct)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(500, ct);
        }

        return await condition();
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

    private async Task SeedAsync(EndToEndFixture.Lane planner, EndToEndFixture.Lane bea, EndToEndFixture.Lane cy, CancellationToken ct)
    {
        // Stand-ins (GAPS.md): no wire command grants tools, writes Vault documents or names agents' handles yet, so the harness does.
        await using var seed = env.Db.CreateBatch();
        foreach (var (agent, tool) in new[]
        {
            (planner.AgentId, "gc.start"), (planner.AgentId, "kanban.create_task"), (planner.AgentId, "kanban.hand_off"),
            (bea.AgentId, "kanban.transition"), (cy.AgentId, "kanban.transition"),
        })
        {
            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, $2, 'e2e-harness') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = agent }, new() { Value = tool } } });
        }

        // The company's owner row: the harness has no first-run, and gc.start adds the owner to every chat it makes.
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO human (id, display_name, role, status) VALUES ($1, 'E2E Owner', 'owner', 'active') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = EndToEndFixture.OwnerId } } });
        foreach (var (agent, handle) in new[] { (planner.AgentId, "team-a"), (bea.AgentId, "team-b"), (cy.AgentId, "team-c") })
        {
            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle")
            { Parameters = { new() { Value = agent }, new() { Value = handle } } });
        }

        seed.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES
              ($1, 'roadmap/phases/p1.md', 'Phase one', 'plan', 'roadmap', '{"kind":"phase","status":"active"}'::jsonb),
              ($1, 'roadmap/objectives/ship-notes.md', 'Ship the release notes', 'plan', 'roadmap', '{"kind":"objective","phase":"p1","status":"active","depends_on":[]}'::jsonb)
            ON CONFLICT DO NOTHING
            """)
        { Parameters = { new() { Value = EndToEndFixture.IntakeVaultId } } });
        await seed.ExecuteNonQueryAsync(ct);
    }

    private async Task<string?> ScalarAsync(string sql, object arg, CancellationToken ct) => await ScalarAsync(sql, [arg], ct);

    private async Task<string?> ScalarAsync(string sql, Guid arg, string arg2, CancellationToken ct) => await ScalarAsync(sql, [arg, arg2], ct);

    private async Task<string?> ScalarAsync(string sql, object[] args, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        foreach (var a in args)
        {
            cmd.Parameters.AddWithValue(a);
        }

        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    private async Task<List<string>> ColumnAsync(string sql, Guid arg, CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = env.Db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(arg);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    private async Task<string> DiagnosticsAsync(string headline, CancellationToken ct)
    {
        var sb = new StringBuilder(headline).AppendLine();
        foreach (var sql in new[]
        {
            "SELECT 'gc ' || type_key || ' ' || title FROM gc WHERE title NOT LIKE 'Smoke test%'",
            "SELECT 'msg ' || gc_id || ' ' || first_seq || ' ' || author_id FROM gc_message ORDER BY gc_id, first_seq",
            "SELECT 'inbox ' || kind || ' ' || state FROM inbox_item",
            "SELECT 'task ' || title || ' ' || state || ' v' || version FROM tasks",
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
        foreach (var request in env.Model.Requests.Where(r => r.Body.Contains("\"role\":\"tool\"", StringComparison.Ordinal)))
        {
            var at = request.Body.LastIndexOf("\"role\":\"tool\"", StringComparison.Ordinal);
            sb.AppendLine("tool result: " + request.Body[at..Math.Min(request.Body.Length, at + 500)]);
        }

        foreach (var line in env.Host.Log.Split('\n').Where(l => !l.StartsWith("info", StringComparison.Ordinal) && !l.Contains("   at ", StringComparison.Ordinal)).TakeLast(40))
        {
            sb.AppendLine(line);
        }

        return sb.ToString();
    }
}
