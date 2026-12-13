using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// A Council vote is announced in the chat (docs/design/10, "Visible vote line" and "Agent tool to open a vote" [PROPOSED, 2026-12-13]; owner ruling 2026-12-12:
/// agents communicate by chat; "Visible vote result"). An agent with the <c>council.open_vote</c> grant calls a vote in its chat; the chat gets a line that mentions the three other
/// agents, read back here over the wire; the voters cast their ballots through <c>council.cast_ballot</c>; the reveal and the decision each get a line with the counts and a
/// mention of the proposer, and no reasoning or voter choice is in any line.
/// </summary>
public sealed class CouncilVoteLineTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private const string _marker = "vote-marker-7d2f";

    [Fact]
    public async Task An_agent_opens_a_vote_and_the_chat_shows_a_line_that_mentions_the_voters_with_the_ballots_still_sealed()
    {
        env.RequireRunning();
        var proposer = EndToEndFixture.LaneOf("vote-a");
        var bea = EndToEndFixture.LaneOf("vote-b");
        var cy = EndToEndFixture.LaneOf("vote-c");
        var dee = EndToEndFixture.LaneOf("vote-d");
        var ct = TestContext.Current.CancellationToken;

        // Stand-ins (GAPS.md): no wire command grants tools or names handles, and the two voters are put into the proposer's chat directly.
        await using (var seed = env.Db.CreateBatch())
        {
            void Sql(string sql, params object[] values)
            {
                var cmd = new NpgsqlBatchCommand(sql);
                foreach (var v in values)
                {
                    cmd.Parameters.Add(new NpgsqlParameter { Value = v });
                }

                seed.BatchCommands.Add(cmd);
            }

            Sql("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'council.open_vote', 'e2e-harness') ON CONFLICT DO NOTHING", proposer.AgentId);
            foreach (var (lane, handle) in new[] { (proposer, "vote-a"), (bea, "vote-b"), (cy, "vote-c"), (dee, "vote-d") })
            {
                Sql("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', $2) ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle", lane.AgentId, handle);
            }

            foreach (var voter in new[] { bea, cy, dee })
            {
                Sql("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING", proposer.GcId, voter.AgentId);
            }

            await seed.ExecuteNonQueryAsync(ct);
        }

        // The voters answer in a few plain words; the stub would otherwise echo the line, mentions included, and the loop guard would rightly stop them.
        env.Model.AddScript(_marker, "Seen. I have cast my ballot.");
        // Each voter casts its own ballot (the tool takes the voter from the caller, so which turn takes which queued call does not matter): two yes, one no. Quorum is three ballots (doc 10).
        foreach (var choice in new[] { "yes", "yes", "no" })
        {
            env.Model.QueueToolCallWithArguments(
                "council.cast_ballot",
                _ => $$"""{"vote_id":"{{VoteIdOf(proposer.GcId)}}","choice":"{{choice}}","reasoning":"The checklist helps us ship. The cost is small."}""",
                _marker);
        }

        env.Model.QueueToolCall(
            "council.open_vote",
            $$"""{"subject":"Adopt the new release checklist {{_marker}}","deadline_hours":24}""",
            "open-the-vote-7d2f");

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-council-line", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(120));
        var run = client.RunAsync(cts.Token);
        try
        {
            await client.SubscribeAsync(WireStreams.GcPrefix + proposer.GcId.ToString("D"), cts.Token);
            await client.RequestAsync<GcSend, GcSendResult>(
                WireTypes.GcSend, new GcSend(proposer.GcId, "Please call a vote on the checklist. open-the-vote-7d2f", [proposer.AgentId], null), cts.Token);

            // The line, read from the chat over the wire: a message that names the motion and mentions both voters, and is not the proposer's turn text.
            WireGcMessage line;
            while (true)
            {
                line = await client.Messages.ReadAsync(cts.Token);
                if (line.Text.StartsWith("vote open ", StringComparison.Ordinal))
                {
                    break;
                }
            }

            Assert.Contains("@vote-b", line.Text, StringComparison.Ordinal);
            Assert.Contains("@vote-c", line.Text, StringComparison.Ordinal);
            Assert.Contains("@vote-d", line.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("@vote-a", line.Text, StringComparison.Ordinal);
            Assert.Contains("Adopt the new release checklist", line.Text, StringComparison.Ordinal);
            Assert.Contains("sealed", line.Text, StringComparison.Ordinal);

            // The voters are mentioned for real (the wire message carries the mentions), so they wake as for any @mention, and they answer in the same chat.
            Assert.Equal(new[] { bea.AgentId, cy.AgentId, dee.AgentId }.Order(), line.Mentions.Order());

            // Every voter's ballot goes in through the real tool. The reveal and the decision each get a line in the chat, read over the wire: the counts and the
            // outcome, a mention of the proposer, and nothing about who voted what.
            var revealed = await ReadLineAsync(client, "vote result ", cts.Token);
            Assert.Contains("yes 2 / no 1", revealed.Text, StringComparison.Ordinal);
            Assert.Equal([proposer.AgentId], revealed.Mentions.ToArray());
            var decided = await ReadLineAsync(client, "vote decided ", cts.Token);
            Assert.Contains("yes (yes 2 / no 1), by the tally.", decided.Text, StringComparison.Ordinal);
            Assert.Equal([proposer.AgentId], decided.Mentions.ToArray());
            Assert.DoesNotContain("The checklist helps us ship", revealed.Text + decided.Text, StringComparison.Ordinal);

            await using var vote = env.Db.CreateCommand("SELECT state FROM council_vote WHERE gc_id = $1 AND subject_ref LIKE '%' || $2 || '%'");
            vote.Parameters.AddWithValue(proposer.GcId);
            vote.Parameters.AddWithValue(_marker);
            Assert.Equal("decided", (string?)await vote.ExecuteScalarAsync(ct));
        }
        catch (OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException(await DiagnosticsAsync(proposer.GcId, proposer.AgentId, ct));
        }
        finally
        {
            await cts.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    private string VoteIdOf(Guid gc)
    {
        using var cmd = env.Db.CreateCommand("SELECT vote_id::text FROM council_vote WHERE gc_id = $1 AND subject_ref LIKE '%' || $2 || '%'");
        cmd.Parameters.AddWithValue(gc);
        cmd.Parameters.AddWithValue(_marker);
        return (string?)cmd.ExecuteScalar() ?? "00000000-0000-0000-0000-000000000000";
    }

    private static async Task<WireGcMessage> ReadLineAsync(WireClient client, string prefix, CancellationToken ct)
    {
        while (true)
        {
            var message = await client.Messages.ReadAsync(ct);
            if (message.Text.StartsWith(prefix, StringComparison.Ordinal))
            {
                return message;
            }
        }
    }

    private async Task<string> DiagnosticsAsync(Guid gc, Guid agent, CancellationToken ct)
    {
        var sb = new System.Text.StringBuilder("No vote line arrived.\n");
        foreach (var (name, sql) in new[]
        {
            ("votes", "SELECT count(*)::text FROM council_vote"),
            ("events", $"SELECT string_agg(seq || ':' || kind || ':' || coalesce(author_id::text,''), ' | ' ORDER BY seq) FROM gc_event WHERE gc_id = '{gc}'"),
            ("inbox", $"SELECT string_agg(kind || ':' || state, ', ') FROM inbox_item WHERE agent_id = '{agent}'"),
            ("grants", $"SELECT string_agg(tool, ',') FROM agent_tool_grant WHERE agent_id = '{agent}'"),
        })
        {
            await using var cmd = env.Db.CreateCommand(sql);
            sb.Append(name).Append(": ").Append(await cmd.ExecuteScalarAsync(CancellationToken.None)).Append('\n');
        }

        foreach (var r in env.Model.Requests.Where(r => r.Body.Contains(_marker, StringComparison.Ordinal) || r.LastUserMessage.Contains("open-the-vote", StringComparison.Ordinal)))
        {
            sb.Append("request offers council.open_vote: ").Append(r.Body.Contains("\"council.open_vote\"", StringComparison.Ordinal))
              .Append("; tool result seen: ").Append(r.Body.Contains("opened", StringComparison.Ordinal)).Append("; last: ").Append(r.LastUserMessage.Length > 200 ? r.LastUserMessage[..200] : r.LastUserMessage).Append('\n');
            var i = r.Body.IndexOf("\"role\":\"tool\"", StringComparison.Ordinal);
            if (i >= 0) sb.Append("tool msg: ").Append(r.Body.AsSpan(i, Math.Min(400, r.Body.Length - i))).Append('\n');
        }

        return sb.ToString();
    }
}
