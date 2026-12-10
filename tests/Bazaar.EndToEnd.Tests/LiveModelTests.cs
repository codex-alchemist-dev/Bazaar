using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Gap 11: the same host, wire and gateway as the smoke tests, with a real model behind the gateway instead of the scripted stub.
/// Runs only when <c>BAZAAR_E2E_LIVE_MODEL=&lt;loopback base url&gt;|&lt;model id&gt;</c> names a local OpenAI-compatible server (llama.cpp, Ollama;
/// docs/design/05, provider kind <c>local</c>). A small model is not deterministic, so these tests assert shape (an answer arrived, a tool was
/// really called, usage was metered with its source), never wording. Results and failure modes: reports/live-local-model-2026-12-10.md.
/// </summary>
public sealed class LiveModelTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private static readonly Guid _projectId = Guid.Parse("0e2e0000-0000-4000-8000-0000000000a1");
    private static readonly Guid _cardId = Guid.Parse("0e2e0000-0000-4000-8000-0000000000c9");

    [Fact]
    public async Task A_mention_is_answered_by_the_live_model_and_metered_with_its_source()
    {
        env.RequireRunning();
        Assert.SkipUnless(EndToEndFixture.LiveModel is not null, EndToEndFixture.LiveModelSkipReason);
        var lane = EndToEndFixture.LaneOf("smoke-answer");
        var ct = TestContext.Current.CancellationToken;
        var client = NewClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(4));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);

        const string question = "Live model check: reply with one short friendly sentence.";
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, question, [lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);

        WireGcMessage? reply = null;
        while (reply is null)
        {
            var message = await client.Messages.ReadAsync(cts.Token);
            if (message.AuthorId == lane.AgentId) reply = message;
        }

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        Assert.False(string.IsNullOrWhiteSpace(reply.Text), "The agent's reply was empty.");
        Assert.DoesNotContain(StubModelServer.ReplyPrefix, reply.Text, StringComparison.Ordinal);

        await using var usage = env.Db.CreateCommand("SELECT source, provider_id, status, input, output FROM gw_usage WHERE agent_id = $1 AND status = 'success' ORDER BY ts DESC LIMIT 1");
        usage.Parameters.AddWithValue(lane.AgentId.ToString("D"));
        await using var reader = await usage.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct), "No successful gw_usage row for the agent.\n" + await UsageAsync(ct));
        Assert.Equal(EndToEndFixture.LiveModel!.ThroughLocalRuntime ? "local" : "freellmapi", reader.GetString(0));
        Assert.True(reader.GetInt64(3) > 0 && reader.GetInt64(4) > 0, "The live model reported no token counts.");
    }

    [Fact]
    public async Task An_assigned_card_is_worked_by_the_live_model_which_calls_a_real_tool()
    {
        env.RequireRunning();
        Assert.SkipUnless(EndToEndFixture.LiveModel is not null, EndToEndFixture.LiveModelSkipReason);
        var lane = EndToEndFixture.LaneOf("board");
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(lane, ct);

        var client = NewClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(6));
        var run = client.RunAsync(cts.Token);
        try
        {
            await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
            var reply = await client.RequestAsync<KanbanAssignRequest, KanbanAssignReply>(
                WireTypes.BoardAssign, new KanbanAssignRequest(_projectId, _cardId, lane.AgentId, 1), cts.Token);
            Assert.Equal(KanbanAssignStatuses.Applied, reply.Status);

            // The model must see the card, choose kanban.transition and pass a valid version. Wait for the turn to finish either way.
            string? turn = null;
            for (var i = 0; i < 300 && turn is not ("done" or "failed" or "completed"); i++)
            {
                await Task.Delay(1000, ct);
                turn = await ScalarAsync("SELECT status FROM turn ORDER BY started_at DESC LIMIT 1", ct);
            }

            var diagnostics = await DiagnosticsAsync(ct);
            var state = await ScalarAsync("SELECT state FROM tasks WHERE id = '" + _cardId.ToString("D") + "'", ct);
            Assert.True(state == "review", "The live model did not move the card to review.\n" + diagnostics);
        }
        finally
        {
            await cts.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    private WireClient NewClient() => new(
        new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-live", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
        TimeProvider.System);

    private async Task SeedAsync(EndToEndFixture.Lane lane, CancellationToken ct)
    {
        await using var seed = env.Db.CreateBatch();
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent (agent_id, name, state) VALUES ($1, 'Smoke', 'active') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = lane.AgentId } } });
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.transition', 'e2e-harness') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = lane.AgentId } } });
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, origin_gc_id) VALUES ($1, $2, 'Write the smoke note', 'in_progress', $3)")
        { Parameters = { new() { Value = _cardId }, new() { Value = _projectId }, new() { Value = lane.GcId } } });
        seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', 'e2e0000000000000000000000000000000000000')")
        { Parameters = { new() { Value = _cardId } } });
        await seed.ExecuteNonQueryAsync(ct);
    }

    private async Task<string?> ScalarAsync(string sql, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        return (await cmd.ExecuteScalarAsync(ct))?.ToString();
    }

    private async Task<string> UsageAsync(CancellationToken ct) => await RowsAsync("SELECT 'usage ' || source || ' ' || coalesce(provider_id,'') || ' ' || status || ' ' || coalesce(error_code,'') FROM gw_usage", ct);

    private async Task<string> DiagnosticsAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append(await RowsAsync("SELECT 'task ' || state || ' v' || version FROM tasks WHERE id = '" + _cardId.ToString("D") + "'", ct));
        sb.Append(await RowsAsync("SELECT 'turn ' || status || ' ' || wake_reason FROM turn", ct));
        sb.Append(await RowsAsync("SELECT 'step ' || n || ' ' || kind || ' ' || status || ' ' || left(coalesce(response::text, ''), 400) FROM turn_step ORDER BY started_at", ct));
        sb.Append(await UsageAsync(ct));
        return sb.ToString();
    }

    private async Task<string> RowsAsync(string sql, CancellationToken ct)
    {
        var sb = new StringBuilder();
        await using var cmd = env.Db.CreateCommand(sql);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) sb.AppendLine(CultureInfo.InvariantCulture, $"{reader.GetString(0)}");
        return sb.ToString();
    }
}
