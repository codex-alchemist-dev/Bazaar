using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Forge steps in the card's chat (docs/design/12, "Forge steps in the card's chat" [PROPOSED]; owner ruling 2026-12-12: GCs are visual). The owner moves a card to Review over the wire, and the system's "Review requested" line arrives on the card's origin chat stream. The PR opened and PR merged lines are read over the
/// wire by the fresh-install proof (<c>scripts/proof/card-to-merge.sh</c>), which has a forge to open and merge a pull request.
/// </summary>
public sealed class ForgeLinesTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    [Fact]
    public async Task Entering_review_says_so_in_the_cards_chat()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("forge-lines");
        var ct = TestContext.Current.CancellationToken;
        var cardId = Guid.NewGuid();
        var projectId = Guid.NewGuid();

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-forge-lines", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);

        await using (var card = env.Db.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, owner_agent_id, origin_gc_id, version) VALUES ($1, $2, 'Forge lines card', 'done', $3, $4, 3)"))
        {
            card.Parameters.AddWithValue(cardId);
            card.Parameters.AddWithValue(projectId);
            card.Parameters.AddWithValue(lane.AgentId);
            card.Parameters.AddWithValue(lane.GcId);
            await card.ExecuteNonQueryAsync(ct);
        }

        await using (var link = env.Db.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'pr', 'acme/sample#9')"))
        {
            link.Parameters.AddWithValue(cardId);
            await link.ExecuteNonQueryAsync(ct);
        }

        var moved = await client.RequestAsync<KanbanMoveRequest, KanbanMoveReply>(WireTypes.BoardMove, new KanbanMoveRequest(projectId, cardId, "review", 3, "reopened for another look"), cts.Token);
        Assert.True(moved.Status == KanbanMoveStatuses.Applied, $"move to Review: {moved.Status} {moved.Reason}");

        while (true)
        {
            var message = await client.Messages.ReadAsync(cts.Token);
            if (message.Text.Contains("Review requested", StringComparison.Ordinal) && message.Text.Contains(cardId.ToString("D"), StringComparison.Ordinal))
            {
                Assert.Contains("acme/sample#9", message.Text, StringComparison.Ordinal);
                Assert.Empty(message.Mentions);
                break;
            }
        }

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
