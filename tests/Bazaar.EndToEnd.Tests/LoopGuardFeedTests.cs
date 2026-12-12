using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The loop guards that need more than a post (docs/design/06 "Loop guards", PROPOSED 2026-12-12), on the real host, gateway, Postgres and wake
/// loop with only the model stubbed: a nested @mention chain trips <c>mention_depth</c>, an identical tool call trips <c>repeat_tool_call</c>,
/// and a wake past the hourly limit trips <c>wakes_per_hour</c> with a <c>guard_event</c> row that has no GC and a Psych Ward stay.
/// </summary>
public sealed class LoopGuardFeedTests(LoopGuardGapsFixture env) : IClassFixture<LoopGuardGapsFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task SendAsync(EndToEndFixture.Lane lane, string text)
    {
        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-loop", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, text, [lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    private async Task<long> CountAsync(string sql, params object[] args)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.AddWithValue(a);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition, TimeSpan within)
    {
        var until = DateTimeOffset.UtcNow + within;
        while (DateTimeOffset.UtcNow < until)
        {
            if (await condition())
                return true;
            await Task.Delay(400, Ct);
        }

        return false;
    }

    [Fact]
    public async Task A_chain_of_agents_mentioning_agents_trips_the_mention_depth_guard_and_the_notice_names_it()
    {
        env.RequireRunning();
        var a = EndToEndFixture.LaneOf("loop-a");
        env.Model.AddScript("depthA-start", "@loopb depthB-ping");
        env.Model.AddScript("depthB-ping", "@loopa depthA-pong");
        env.Model.AddScript("depthA-pong", "@loopb depthB-ping");

        await SendAsync(a, "depthA-start go");

        // A's first post is depth 1, B's reply depth 2, A's next reply depth 3 (limit 2): refused.
        Assert.True(
            await WaitForAsync(async () => await CountAsync("SELECT count(*) FROM guard_event WHERE gc_id = $1 AND kind = 'mention_depth'", a.GcId) > 0, TimeSpan.FromSeconds(120)),
            "no mention_depth guard_event row. Host log:\n" + env.Host.Log);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM guard_event WHERE gc_id = $1 AND kind = 'ping_pong'", a.GcId));
        Assert.True(await CountAsync("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND payload::text LIKE '%mention_depth%'", a.GcId) >= 1, "no mention_depth notice in the GC");
    }

    [Fact]
    public async Task The_same_tool_call_three_times_in_a_row_is_stopped_on_the_third_and_recorded_in_the_gc()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("loop-tool");
        var call = """{"taskId":"0e2e0000-0000-4000-8000-0000000004f1","to":"review","expectedVersion":1,"reason":"loop"}""";
        for (var i = 0; i < 3; i++)
            env.Model.QueueToolCall("kanban.transition", call, "toolrepeat");

        await SendAsync(lane, "toolrepeat please");

        Assert.True(
            await WaitForAsync(async () => await CountAsync("SELECT count(*) FROM guard_event WHERE gc_id = $1 AND kind = 'repeat_tool_call'", lane.GcId) > 0, TimeSpan.FromSeconds(120)),
            "no repeat_tool_call guard_event row. Host log:\n" + env.Host.Log);
        Assert.True(await CountAsync("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND payload::text LIKE '%repeat_tool_call%'", lane.GcId) >= 1, "no repeat_tool_call notice in the GC");
        Assert.True(await CountAsync("SELECT count(*) FROM ward_stay WHERE trigger = 'loop_guard' AND agent_id = $1", lane.AgentId) >= 1, "the agent is not in the Psych Ward");
    }

    [Fact]
    public async Task Polling_with_the_same_tool_call_in_every_turn_does_not_trip_the_repeat_guard()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("loop-poll");
        var call = """{"taskId":"0e2e0000-0000-4000-8000-0000000004f2","to":"review","expectedVersion":1,"reason":"poll"}""";

        // Limit is 2 in a row; three turns each make the identical call once (owner, 2026-12-12: the run is per turn).
        for (var i = 1; i <= 3; i++)
        {
            var before = await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", lane.GcId, lane.AgentId);
            env.Model.QueueToolCall("kanban.transition", call, $"pollturn-{i}");
            await SendAsync(lane, $"pollturn-{i} please");
            Assert.True(
                await WaitForAsync(async () => await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", lane.GcId, lane.AgentId) > before, TimeSpan.FromSeconds(90)),
                $"poll turn {i} was not answered");
        }

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM guard_event WHERE gc_id = $1 AND kind = 'repeat_tool_call'", lane.GcId));
    }

    [Fact]
    public async Task A_wake_past_the_hourly_limit_posts_a_notice_in_the_agents_last_gc_and_sends_the_agent_to_the_ward()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("loop-wake");

        for (var i = 1; i <= LoopGuardGapsFixture.WakesPerHour; i++)
        {
            var before = await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", lane.GcId, lane.AgentId);
            await SendAsync(lane, $"wakecount-{i} please");
            Assert.True(
                await WaitForAsync(async () => await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", lane.GcId, lane.AgentId) > before, TimeSpan.FromSeconds(90)),
                $"mention {i} was not answered");
        }

        await SendAsync(lane, "wakecount-4 please");

        Assert.True(
            await WaitForAsync(async () => await CountAsync("SELECT count(*) FROM guard_event WHERE gc_id = $1 AND kind = 'wakes_per_hour'", lane.GcId) > 0, TimeSpan.FromSeconds(90)),
            "no wakes_per_hour guard_event row. Host log:\n" + env.Host.Log);
        Assert.True(await CountAsync("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND payload::text LIKE '%wakes_per_hour%'", lane.GcId) >= 1, "no wakes_per_hour notice in the agent's last GC");
        Assert.True(await CountAsync("SELECT count(*) FROM ward_stay WHERE trigger = 'loop_guard' AND agent_id = $1", lane.AgentId) >= 1, "the agent is not in the Psych Ward");
        Assert.Equal(0, env.Model.Requests.Count(r => r.LastUserMessage.Contains("wakecount-4", StringComparison.Ordinal)));
    }
}
