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

        // Owner ruling 2026-12-12: agents speak in the chat. The resume turn's reply is read back from the card's origin chat over the wire.
        var client = NewClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + a.GcId.ToString("D"), cts.Token);

        await InsertCardAsync(cardId, a.AgentId, a.GcId, ct);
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

        // Two visible lines, in either order: the system's note that the owner is being woken (it does not mention the agent, so the wake is not doubled), and the agent's own reply.
        WireGcMessage? note = null, reply = null;
        while (note is null || reply is null)
        {
            var message = await client.Messages.ReadAsync(cts.Token);
            if (message.AuthorId == a.AgentId)
            {
                reply ??= message;
            }
            else if (message.Text.Contains("is being woken to carry on", StringComparison.Ordinal) && message.Text.Contains(cardId.ToString("D"), StringComparison.Ordinal))
            {
                note ??= message;
            }
        }

        Assert.True(note.Text.Contains("Stalled work", StringComparison.Ordinal), "note: " + note.Text);
        Assert.True(note.Text.Contains(cardId.ToString("D"), StringComparison.Ordinal), "note: " + note.Text);
        Assert.Empty(note.Mentions);
        Assert.False(string.IsNullOrWhiteSpace(reply.Text), "The resumed agent said nothing in the card's chat.");
        await StopAsync(cts, run);

        // The ledger row is in Postgres (migration ryusei/0005), so the caps and the reassign clock survive a restart.
        Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM revive_resume WHERE task_id = $1 AND n = 1 AND card_version = 3", cardId, null, ct));

        // A card that moved on is left alone: no further wake after it reached Review.
        await Task.Delay(TimeSpan.FromSeconds(8), ct);
        Assert.Equal("1", await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1 AND source_ref LIKE 'kanban:resume:' || $2::text || ':%'", a.AgentId, cardId, ct));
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
        var client = NewClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(200));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + a.GcId.ToString("D"), cts.Token);
        await InsertCardAsync(cardId, a.AgentId, a.GcId, ct);

        var state = await WaitForStateAsync(cardId, "ready", 120, ct);
        Assert.True(state == "ready", await DiagnosticsAsync("The stalled card was never handed back to Ready.", ct));
        Assert.True(int.Parse(await ScalarAsync("SELECT count(*)::text FROM inbox_item WHERE kind = 'assignment' AND agent_id = $1 AND source_ref LIKE 'kanban:resume:' || $2::text || ':%'", a.AgentId, cardId, ct) ?? "0", CultureInfo.InvariantCulture) >= 2,
            await DiagnosticsAsync("Handed back before the minimum number of resumes.", ct));

        // The hand-back is a message in the card's chat that a client's message stream carries: it names the card and why, and does not mention the agent (owner ruling 2026-12-12).
        // The reason line of the board's own transition is a `system` event with the reason in its payload; it stays in the log as well.
        var line = await ReadUntilAsync(client, m => m.Text.Contains("is back in Ready", StringComparison.Ordinal) && m.Text.Contains(cardId.ToString("D"), StringComparison.Ordinal), cts.Token);
        Assert.Contains("stalled: no progress", line.Text, StringComparison.Ordinal);
        Assert.Contains(cardId.ToString("D"), line.Text, StringComparison.Ordinal);
        Assert.Empty(line.Mentions);
        await StopAsync(cts, run);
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

    private async Task InsertCardAsync(Guid cardId, Guid ownerId, Guid gcId, CancellationToken ct)
    {
        await using var card = env.Db.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, owner_agent_id, origin_gc_id, version) VALUES ($1, $2, 'Stalled work', 'in_progress', $3, $4, 3)");
        card.Parameters.AddWithValue(cardId);
        card.Parameters.AddWithValue(EndToEndFixture.ReviveProjectId);
        card.Parameters.AddWithValue(ownerId);
        card.Parameters.AddWithValue(gcId);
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
