using System.Globalization;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Resume of stalled In progress cards (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]). A card sits In progress with an agent that has nothing queued.
/// The revive pass writes a wake after the idle gap and the agent finishes the card; and a card whose agent makes no progress is handed back to Ready after the timeout, where
/// Dispatch offers it to a different agent and never to the one that stalled.
/// </summary>
public sealed class ReviveTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    [Fact]
    public async Task A_stalled_in_progress_card_is_re_woken_and_the_agent_moves_it_to_review()
    {
        env.RequireRunning();
        var a = EndToEndFixture.LaneOf("revive-a");
        var ct = TestContext.Current.CancellationToken;
        var cardId = Guid.NewGuid();
        await GrantAsync(a.AgentId, ct);
        await using (var handle = env.Db.CreateCommand("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', 'rvv-a') ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle"))
        {
            handle.Parameters.AddWithValue(a.AgentId);
            await handle.ExecuteNonQueryAsync(ct);
        }

        var title = "Stalled work " + cardId.ToString("N")[..8];

        // Owner ruling 2026-12-12: agents speak in the chat. The resume turn's reply is read back from the card's origin chat over the wire.
        var client = NewClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + a.GcId.ToString("D"), cts.Token);

        await InsertCardAsync(cardId, a.AgentId, a.GcId, ct, title);
        await using (var link = env.Db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', 'e2e0000000000000000000000000000000000002')"))
        {
            link.Parameters.AddWithValue(cardId);
            await link.ExecuteNonQueryAsync(ct);
        }

        // Only the resume wake shows the model the card id, so the queued call fires on that turn and no other.
        env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"review","expectedVersion":3,"reason":"Done after resume."}""", cardId.ToString("D"));

        Assert.True(await WaitForStateAsync(cardId, "review", 90, ct) == "review", await DiagnosticsAsync("The stalled card was never re-woken to Review.", ct));
        var wakes = await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1 AND source_ref LIKE 'kanban:resume:' || $2::text || ':%'", a.AgentId, cardId, ct);
        Assert.True(wakes == "1", await DiagnosticsAsync("Expected exactly one resume wake, saw " + wakes, ct));

        // Read the chat in order: the system line that asks for the resume comes before the agent's reply.
        var lines = new List<WireGcMessage>();
        WireGcMessage reply;
        do
        {
            reply = await client.Messages.ReadAsync(cts.Token);
            lines.Add(reply);
        }
        while (reply.AuthorId != a.AgentId || !reply.Text.Contains(cardId.ToString("D"), StringComparison.Ordinal));
        Assert.False(string.IsNullOrWhiteSpace(reply.Text), "The resumed agent said nothing in the card's chat.");
        await StopAsync(cts, run);

        // The ledger row is in Postgres (migration ryusei/0005), so the caps and the reassign clock survive a restart.
        Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM revive_resume WHERE task_id = $1 AND n = 1 AND card_version = 3", cardId, null, ct));

        // A card that moved on is left alone: no further wake after it reached Review.
        await Task.Delay(TimeSpan.FromSeconds(8), ct);
        Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1 AND source_ref LIKE 'kanban:resume:' || $2::text || ':%'", a.AgentId, cardId, ct));

        // The resume wake has its chat line: exactly one, pinging the owner and naming the card.
        var resumeLine = Assert.Single(lines, m => m.AuthorId == Guid.Empty && m.Text.Contains($"is asked to resume \"{title}\" (still In progress): no activity on it", StringComparison.Ordinal));
        Assert.StartsWith("@rvv-a", resumeLine.Text, StringComparison.Ordinal);
        Assert.Contains(resumeLine.Mentions, id => id == a.AgentId);
    }

    [Fact]
    public async Task A_card_with_no_progress_goes_back_to_ready_and_is_offered_to_another_agent()
    {
        env.RequireRunning();
        var a = EndToEndFixture.LaneOf("revive-a");
        var b = EndToEndFixture.LaneOf("revive-b");
        var ct = TestContext.Current.CancellationToken;
        var cardId = Guid.NewGuid();
        await using (var member = env.Db.CreateCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING"))
        {
            member.Parameters.AddWithValue(a.GcId);
            member.Parameters.AddWithValue(b.AgentId);
            await member.ExecuteNonQueryAsync(ct);
        }

        // No call is queued for this card, so every turn on it ends with a plain reply and the card never changes.
        await InsertCardAsync(cardId, a.AgentId, a.GcId, ct);

        var state = await WaitForStateAsync(cardId, "ready", 120, ct);
        Assert.True(state == "ready", await DiagnosticsAsync("The stalled card was never handed back to Ready.", ct));
        Assert.True(int.Parse(await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1 AND source_ref LIKE 'kanban:resume:' || $2::text || ':%'", a.AgentId, cardId, ct) ?? "0", CultureInfo.InvariantCulture) >= 2,
            await DiagnosticsAsync("Handed back before the minimum number of resumes.", ct));

        // The hand-back leaves a system line in the card's chat (doc 12 transition table: "GC line"), from the system actor, and it says why. It is a `system` event with
        // the reason in its payload (TaskService reason lines), not a text message, so it is read from the log and not from the message stream.
        Assert.Equal("1", await ScalarAsync(
            "SELECT count(*)::text FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND author_kind = 'system' AND payload->>'to' = 'ready' AND payload->>'reason' LIKE 'stalled: no progress%' AND payload->>'task_id' = $2::text",
            a.GcId, cardId, ct));

        // Dispatch offers it to the other agent, and the stalled agent is never offered it again.
        string? owner = null;
        for (var i = 0; i < 60 && owner is null; i++)
        {
            await Task.Delay(500, ct);
            owner = await ScalarAsync("SELECT owner_agent_id::text FROM tasks WHERE id = $1", cardId, null, ct);
        }

        Assert.True(owner == b.AgentId.ToString("D"), await DiagnosticsAsync("Dispatch did not offer the handed-back card to the other agent (owner " + owner + ").", ct));
        Assert.Equal("0", await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1 AND source_ref LIKE 'kanban:assign:' || $2::text || ':%'", a.AgentId, cardId, ct));
        Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM card_offer_exclusion WHERE task_id = $1", cardId, null, ct));
    }

    private WireClient NewClient() => new(
        new WebSocketWireTransportFactory(env.Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-revive", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
        TimeProvider.System);

    private static async Task<WireGcMessage> ReadUntilAsync(WireClient client, Func<WireGcMessage, bool> match, CancellationToken ct)
    {
        while (true)
        {
            var message = await client.Messages.ReadAsync(ct);
            if (match(message))
            {
                return message;
            }
        }
    }

    private static async Task StopAsync(CancellationTokenSource cts, Task run)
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

    private async Task GrantAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.transition', 'e2e-harness') ON CONFLICT DO NOTHING");
        cmd.Parameters.AddWithValue(agentId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task InsertCardAsync(Guid cardId, Guid ownerId, Guid gcId, CancellationToken ct, string title = "Stalled work")
    {
        await using var card = env.Db.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, owner_agent_id, origin_gc_id, version) VALUES ($1, $2, $5, 'in_progress', $3, $4, 3)");
        card.Parameters.AddWithValue(cardId);
        card.Parameters.AddWithValue(EndToEndFixture.ReviveProjectId);
        card.Parameters.AddWithValue(ownerId);
        card.Parameters.AddWithValue(gcId);
        card.Parameters.AddWithValue(title);
        await card.ExecuteNonQueryAsync(ct);
    }

    private async Task<string?> WaitForStateAsync(Guid cardId, string state, int seconds, CancellationToken ct)
    {
        string? seen = null;
        for (var i = 0; i < seconds * 2 && seen != state; i++)
        {
            await Task.Delay(500, ct);
            seen = await ScalarAsync("SELECT state FROM tasks WHERE id = $1", cardId, null, ct);
        }

        return seen;
    }

    private async Task<string?> ScalarAsync(string sql, Guid a, Guid? b, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(a);
        if (b is { } second)
        {
            cmd.Parameters.AddWithValue(second);
        }

        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    private Task<string?> ScalarAsync(string sql, Guid a, Guid b, CancellationToken ct) => ScalarAsync(sql, a, (Guid?)b, ct);

    private async Task<string> DiagnosticsAsync(string headline, CancellationToken ct)
    {
        var sb = new StringBuilder(headline).AppendLine();
        foreach (var sql in new[]
        {
            "SELECT 'inbox ' || kind || ' ' || state || ' ' || agent_id || ' ' || coalesce(source_ref, '-') FROM inbox_item WHERE source_ref LIKE 'kanban:%'",
            "SELECT 'task ' || state || ' v' || version || ' ' || coalesce(owner_agent_id::text, '-') FROM tasks WHERE project_id = '" + EndToEndFixture.ReviveProjectId + "'",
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

        foreach (var line in env.Host.Log.Split('\n').Where(l => !l.StartsWith("info", StringComparison.Ordinal) && !l.Contains("   at ", StringComparison.Ordinal)).TakeLast(40))
        {
            sb.AppendLine(line);
        }

        return sb.ToString();
    }
}
