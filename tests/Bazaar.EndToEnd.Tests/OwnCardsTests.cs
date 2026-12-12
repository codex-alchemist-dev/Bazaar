using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// An agent sees its own open cards (docs/design/12, "Own open cards" [PROPOSED]; doc 06, "Context assembly"). The agent owns a card In
/// progress and is woken by a plain mention, which names no card. The first model call must already carry the card in its context,
/// and a <c>kanban.list_mine</c> call must return it.
/// </summary>
public sealed class OwnCardsTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private const string _title = "Finish the owned card marker";
    private const string _marker = "own-cards-marker-4c1d";

    [Fact]
    public async Task A_woken_agent_sees_its_open_card_in_context_and_lists_it_with_the_tool()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("own-cards");
        var ct = TestContext.Current.CancellationToken;
        var cardId = Guid.CreateVersion7();
        await using (var seed = env.Db.CreateBatch())
        {
            // Stand-in (GAPS.md): no wire command grants tools, so the harness does.
            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.list_mine', 'e2e-harness') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = lane.AgentId } } });
            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, origin_gc_id, owner_agent_id) VALUES ($1, $2, $3, 'in_progress', $4, $5)")
            { Parameters = { new() { Value = cardId }, new() { Value = Guid.CreateVersion7() }, new() { Value = _title }, new() { Value = lane.GcId }, new() { Value = lane.AgentId } } });
            await seed.ExecuteNonQueryAsync(ct);
        }

        env.Model.QueueToolCall("kanban.list_mine", "{}", _marker);

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-own-cards", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        try
        {
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend, new GcSend(lane.GcId, "What are you working on? " + _marker, [lane.AgentId], null), cts.Token);

            // The turn's first call carries the card; its second carries the tool result (the only place "truncated" appears).
            var cardInContext = false;
            var toolResult = false;
            for (var i = 0; i < 120 && !(cardInContext && toolResult); i++)
            {
                await Task.Delay(500, ct);
                var mine = env.Model.Requests.Where(r => r.Body.Contains(_marker, StringComparison.Ordinal)).ToList();
                cardInContext = mine.Any(r => r.Body.Contains(_title, StringComparison.Ordinal) && r.Body.Contains("Your open cards", StringComparison.Ordinal));
                toolResult = mine.Any(r => r.Body.Contains("truncated", StringComparison.Ordinal) && r.Body.Contains(cardId.ToString("D"), StringComparison.Ordinal));
            }

            Assert.True(cardInContext, await DiagnosticsAsync("The turn's context did not carry the open card.", ct));
            Assert.True(toolResult, await DiagnosticsAsync("kanban.list_mine did not return the card.", ct));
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

    private async Task<string> DiagnosticsAsync(string headline, CancellationToken ct)
    {
        var sb = new StringBuilder(headline).AppendLine();
        foreach (var sql in new[]
        {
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
