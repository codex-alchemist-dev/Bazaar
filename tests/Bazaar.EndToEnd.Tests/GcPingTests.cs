using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Agents talk in the open (owner, 2026-12-12: "GCs are intentionally visual ... ping. message. attach."). Peer review (docs/design/12, "Peer review
/// of cards in Review" [PROPOSED]): a card in Review gets a request message in its chat that mentions the reviewer, the reviewer answers in the chat and moves the
/// card. Cover (docs/design/09, "Cover takes mentions in the open" [PROPOSED]): a mention for an agent that cannot answer is handed to its cover by a message in the
/// same chat, and the cover answers there. Every step is read back from the chat over the wire, so the test fails if the words are not in the GC.
/// </summary>
public sealed class GcPingTests(GcPingFixture env) : IClassFixture<GcPingFixture>
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(90);

    private static WireClient NewClient(GcPingFixture env) => new(
        new WebSocketWireTransportFactory(env.Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-team-chat", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
        TimeProvider.System);

    [Theory]
    [InlineData("done")]
    [InlineData("in_progress")]
    public async Task A_card_in_Review_is_asked_for_review_in_its_chat_and_the_reviewer_answers_there_and_moves_it(string verdict)
    {
        env.RequireRunning();
        var eng = EndToEndFixture.LaneOf("review-eng");
        var rev = EndToEndFixture.LaneOf("review-rev");
        var ct = TestContext.Current.CancellationToken;
        var cardId = Guid.NewGuid();
        var title = "Parser fix " + cardId.ToString("N")[..8];
        var reason = verdict == "done" ? "" : ",\"reason\":\"Needs a test for the empty input.\"";
        // The reviewer's turn is the only one whose last message holds the card's title: the request message names it.
        env.Model.QueueToolCall("kanban.transition", $$"""{"taskId":"{{cardId:D}}","to":"{{verdict}}","expectedVersion":3{{reason}}}""", title);

        var client = NewClient(env);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_wait);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + eng.GcId.ToString("D"), cts.Token);

        await using (var insert = env.Db.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, owner_agent_id, origin_gc_id, version) VALUES ($1, $2, $3, 'review', $4, $5, 3)"))
        {
            insert.Parameters.AddWithValue(cardId);
            insert.Parameters.AddWithValue(Guid.NewGuid());
            insert.Parameters.AddWithValue(title);
            insert.Parameters.AddWithValue(eng.AgentId);
            insert.Parameters.AddWithValue(eng.GcId);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await using (var link = env.Db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'commit', 'e2e1111111111111111111111111111111111111')"))
        {
            link.Parameters.AddWithValue(cardId);
            await link.ExecuteNonQueryAsync(ct);
        }

        // The ping: a message in the card's chat, mentioning the reviewer, naming the card and its commit.
        var request = await ReadUntilAsync(client, m => m.Text.Contains(title, StringComparison.Ordinal) && m.Text.Contains("review requested", StringComparison.Ordinal), cts.Token);
        Assert.Contains("@rvr", request.Text, StringComparison.Ordinal);
        Assert.Contains("e2e111111111", request.Text, StringComparison.Ordinal);
        Assert.Contains("Edie", request.Text, StringComparison.Ordinal);
        Assert.NotEqual(rev.AgentId, request.AuthorId);
        Assert.NotEqual(eng.AgentId, request.AuthorId);

        // The reviewer was not in the chat: it was added in the open, by a member_added line in the log.
        await using (var member = env.Db.CreateCommand("SELECT count(*) FROM gc_member WHERE gc_id = $1 AND principal_id = $2 AND left_seq IS NULL"))
        {
            member.Parameters.AddWithValue(eng.GcId);
            member.Parameters.AddWithValue(rev.AgentId);
            Assert.Equal(1L, await member.ExecuteScalarAsync(ct));
        }

        // The reply: the reviewer speaks in the same chat.
        var reply = await ReadUntilAsync(client, m => m.AuthorId == rev.AgentId, cts.Token);
        Assert.StartsWith(StubModelServer.ReplyPrefix, reply.Text, StringComparison.Ordinal);

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        // The card moved on the reviewer's word.
        var state = "";
        for (var i = 0; i < 40 && state != verdict; i++)
        {
            await using var read = env.Db.CreateCommand("SELECT state FROM tasks WHERE id = $1");
            read.Parameters.AddWithValue(cardId);
            state = (string?)await read.ExecuteScalarAsync(ct) ?? "";
            if (state != verdict)
            {
                await Task.Delay(250, ct);
            }
        }

        Assert.Equal(verdict, state);
    }

    [Fact]
    public async Task A_reviewer_who_leaves_the_card_in_Review_is_reminded_in_the_same_chat()
    {
        env.RequireRunning();
        var eng = EndToEndFixture.LaneOf("review-eng");
        var rev = EndToEndFixture.LaneOf("review-rev");
        var ct = TestContext.Current.CancellationToken;
        var cardId = Guid.NewGuid();
        var title = "Quiet card " + cardId.ToString("N")[..8];

        // No tool call is queued for this card: the reviewer talks in the chat but never moves the card, so it stays in Review.
        var client = NewClient(env);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_wait);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + eng.GcId.ToString("D"), cts.Token);

        await using (var insert = env.Db.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, owner_agent_id, origin_gc_id, version) VALUES ($1, $2, $3, 'review', $4, $5, 3)"))
        {
            insert.Parameters.AddWithValue(cardId);
            insert.Parameters.AddWithValue(Guid.NewGuid());
            insert.Parameters.AddWithValue(title);
            insert.Parameters.AddWithValue(eng.AgentId);
            insert.Parameters.AddWithValue(eng.GcId);
            await insert.ExecuteNonQueryAsync(ct);
        }

        var request = await ReadUntilAsync(client, m => m.Text.Contains(title, StringComparison.Ordinal) && m.Text.Contains("review requested", StringComparison.Ordinal), cts.Token);
        Assert.Contains("@rvr", request.Text, StringComparison.Ordinal);

        // The reminder is a second message in the same chat that mentions the same reviewer and names the card.
        var reminder = await ReadUntilAsync(client, m => m.Text.Contains(title, StringComparison.Ordinal) && m.Text.Contains("still waiting for your review", StringComparison.Ordinal), cts.Token);
        Assert.Contains("@rvr", reminder.Text, StringComparison.Ordinal);
        Assert.NotEqual(request.Text, reminder.Text);
        Assert.NotEqual(rev.AgentId, reminder.AuthorId);

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task A_mention_for_an_agent_that_cannot_answer_is_handed_to_its_cover_in_the_chat_and_the_cover_answers_there()
    {
        env.RequireRunning();
        var primary = EndToEndFixture.LaneOf("cover-primary");
        var cover = EndToEndFixture.LaneOf("cover-cover");
        var ct = TestContext.Current.CancellationToken;
        env.Model.AddScript("Please answer it for them in this chat", "Covering for Eli: the plan looks fine to me.");

        var client = NewClient(env);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_wait);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + primary.GcId.ToString("D"), cts.Token);

        const string question = "Eli, can you look over the release plan?";
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(primary.GcId, question, [primary.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);

        // The ping: a message in the same chat that mentions the cover and says who it covers for and why.
        WireGcMessage handOver;
        try
        {
            handOver = await ReadUntilAsync(client, m => m.Text.Contains("covering for Eli", StringComparison.Ordinal), cts.Token);
        }
        catch (OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException(await DiagnosticsAsync(primary.AgentId, ct));
        }

        Assert.Contains("@cora", handOver.Text, StringComparison.Ordinal);
        Assert.Contains("retired", handOver.Text, StringComparison.Ordinal);
        Assert.NotEqual(cover.AgentId, handOver.AuthorId);

        // The reply: the cover speaks in the same chat and labels itself.
        var reply = await ReadUntilAsync(client, m => m.AuthorId == cover.AgentId, cts.Token);
        Assert.StartsWith("Covering for Eli:", reply.Text, StringComparison.Ordinal);

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        // Eli never answered, and the mention that waited for Eli is done, so Eli does not answer it twice on return.
        await using var items = env.Db.CreateCommand("SELECT state FROM inbox_item WHERE agent_id = $1 AND kind = 'mention' ORDER BY created_at");
        items.Parameters.AddWithValue(primary.AgentId);
        var states = new List<string>();
        await using (var reader = await items.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                states.Add(reader.GetString(0));
            }
        }

        Assert.NotEmpty(states);
        Assert.All(states, s => Assert.Equal("done", s));
    }

    private async Task<string> DiagnosticsAsync(Guid agentId, CancellationToken ct)
    {
        var sb = new System.Text.StringBuilder("No cover hand-over message arrived.\n");
        foreach (var sql in new[]
        {
            "SELECT 'inbox ' || kind || ' ' || state || ' ' || agent_id || ' ' || coalesce(gc_seq::text, '-') FROM inbox_item",
            "SELECT 'availability ' || agent_id || ' ' || state || ' ' || coalesce(overlay, '-') || ' ' || reason FROM availability",
            "SELECT 'schedule ' || agent_id || ' cover=' || coalesce(cover_agent_id::text, '-') FROM agent_schedule",
            "SELECT 'agent ' || agent_id || ' ' || state || ' ' || coalesce(role, '-') FROM agent",
        })
        {
            await using var cmd = env.Db.CreateCommand(sql);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                sb.AppendLine(reader.GetString(0));
            }
        }

        foreach (var line in env.Host.Log.Split('\n').Where(l => l.Contains("over", StringComparison.OrdinalIgnoreCase) || l.StartsWith("fail", StringComparison.Ordinal) || l.StartsWith("warn", StringComparison.Ordinal)).TakeLast(40))
        {
            sb.AppendLine(line);
        }

        sb.AppendLine("primary agent: " + agentId);
        return sb.ToString();
    }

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
}
