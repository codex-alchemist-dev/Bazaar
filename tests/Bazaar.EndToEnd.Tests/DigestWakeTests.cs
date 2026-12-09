using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The wake rule for a message that does not mention the agent (docs/design/06 "Wake model"; docs/design/01 gc_type table), on the real host.
/// In a general chat the message reaches the agent through the digest; in a direct message (a two-member GC of type dm) it wakes the agent
/// at once as the mention/DM reason. The producer is the digest module, which needs to know which members are agents.
/// </summary>
public sealed class DigestWakeTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private WireClient NewClient(string credential) => new(
        new WebSocketWireTransportFactory(env.Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-digest", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = credential },
        TimeProvider.System);

    private async Task SendUnmentionedAsync(EndToEndFixture.Lane lane, string text)
    {
        var client = NewClient(EndToEndFixture.DevToken);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, text, [], null), cts.Token);
        Assert.True(sent.N >= 1);
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    private async Task<(string State, DateTimeOffset DueAt, DateTimeOffset CreatedAt)?> InboxRowAsync(EndToEndFixture.Lane lane, string kind)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await using var cmd = env.Db.CreateCommand("SELECT state, due_at, created_at FROM inbox_item WHERE agent_id = $1 AND gc_id = $2 AND kind = $3");
            cmd.Parameters.AddWithValue(lane.AgentId);
            cmd.Parameters.AddWithValue(lane.GcId);
            cmd.Parameters.AddWithValue(kind);
            await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            if (await reader.ReadAsync(TestContext.Current.CancellationToken))
                return (reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetFieldValue<DateTimeOffset>(2));
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        return null;
    }

    [Fact]
    public async Task An_unmentioned_message_in_a_general_chat_reaches_the_agent_as_a_pending_digest_row()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("digest-general");

        await SendUnmentionedAsync(lane, "A plain note nobody is mentioned in.");

        var row = await InboxRowAsync(lane, "gc_digest");
        Assert.NotNull(row);
        // The digest is due at the next digest time, not now, so the agent is not woken for it yet.
        Assert.Equal("pending", row.Value.State);
        Assert.True(row.Value.DueAt > row.Value.CreatedAt.AddMinutes(1));
    }

    [Fact]
    public async Task An_unmentioned_message_in_a_direct_message_wakes_the_agent_now()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("digest-dm");

        await SendUnmentionedAsync(lane, "Hello, no mention needed in a DM.");

        var row = await InboxRowAsync(lane, "mention");
        Assert.NotNull(row);
        Assert.True(row.Value.DueAt <= row.Value.CreatedAt.AddSeconds(5));
    }
}
