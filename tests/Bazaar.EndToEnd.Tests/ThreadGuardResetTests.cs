using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The loop guard counts agent messages "since a human message" (docs/design/06, "Loop guards and scheduling"). On the real host, an owner who keeps
/// talking to one agent keeps getting answers, however many: each person's message resets the thread's count. Before the reset was wired the
/// count only climbed, and after the limit every post of every agent in the GC was refused until the process restarted.
/// </summary>
public sealed class ThreadGuardResetTests(ThreadResetFixture env) : IClassFixture<ThreadResetFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_owner_who_keeps_talking_to_an_agent_gets_an_answer_every_time_past_the_thread_message_limit()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("guard-reset");
        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-reset", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMinutes(4));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);

        // Twice the limit, one question at a time.
        for (var i = 1; i <= ThreadResetFixture.ThreadAgentMessages * 2; i++)
        {
            var question = $"reset-question-{i}";
            await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, question, [lane.AgentId], null), cts.Token);
            while (true)
            {
                var message = await client.Messages.ReadAsync(cts.Token);
                if (message.AuthorId == lane.AgentId && message.Text.Contains(question, StringComparison.Ordinal))
                    break;
            }
        }

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        await using var trips = env.Db.CreateCommand("SELECT count(*) FROM guard_event WHERE gc_id = $1");
        trips.Parameters.AddWithValue(lane.GcId);
        Assert.Equal(0L, (long)(await trips.ExecuteScalarAsync(Ct))!);
    }
}
