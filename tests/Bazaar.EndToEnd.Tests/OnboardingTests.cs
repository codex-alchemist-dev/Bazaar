using System.Text.Json;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Bazaar.Server.Agents.Onboarding;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Docs/design/06, "Onboarding of hired agents" [PROPOSED], on the real host: an agent in Onboarding takes one tool-less wake, introduces itself in
/// its home GC, becomes Active, and then answers a mention like any other agent. Until then it takes no other wake.
/// </summary>
public sealed class OnboardingTests(OnboardingFixture env) : IClassFixture<OnboardingFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<long> CountAsync(string sql, params object[] args)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        foreach (var arg in args)
        {
            cmd.Parameters.AddWithValue(arg);
        }

        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<string> StateAsync(Guid agent)
    {
        await using var cmd = env.Db.CreateCommand("SELECT state FROM agent WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(agent);
        return (string)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<bool> WaitAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < until)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(250, Ct);
        }

        return await condition();
    }

    [Fact]
    public async Task An_onboarding_agent_introduces_itself_with_no_tools_then_becomes_active_and_answers_a_mention()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("onboarding");
        var home = OnboardingKeys.HomeGcId(lane.AgentId);

        // The pass queues the item, the wake runs, the reply goes to the home GC, and the pass activates the agent.
        Assert.True(
            await WaitAsync(async () => await StateAsync(lane.AgentId) == "active", TimeSpan.FromSeconds(90)),
            "The onboarding agent never became Active.");

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM inbox_item WHERE agent_id = $1 AND kind = 'onboarding' AND state = 'done'", lane.AgentId));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", home, lane.AgentId));

        // One model call for the introduction, with no tool offered (read-only floor), and the brief in its prompt.
        var requests = env.Model.Requests.Where(r => r.LastUserMessage.Contains("this is your onboarding", StringComparison.Ordinal)).ToList();
        var request = Assert.Single(requests);
        using var body = JsonDocument.Parse(request.Body);
        Assert.True(!body.RootElement.TryGetProperty("tools", out var tools) || tools.GetArrayLength() == 0, "The onboarding wake offered tools.");

        // Active now: an ordinary mention is answered.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMinutes(3));
        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-onboarding", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, "Welcome aboard, what is on the board?", [lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);
        Assert.True(
            await WaitAsync(async () => await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", lane.GcId, lane.AgentId) >= 1, TimeSpan.FromSeconds(60)),
            "The activated agent did not answer a mention.");

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }
}
