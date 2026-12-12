using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Agents cannot overspend or loop while nobody watches (docs/design/48 section 11, docs/design/06 "Loop guards and scheduling", "Quota and spend
/// limits still apply"), on the real host process, real gateway, real Postgres and the real wake loop. Only the model is a stub: it reports 19
/// tokens for every call.
/// </summary>
public sealed class BudgetAndLoopGuardTests(BudgetGuardFixture env) : IClassFixture<BudgetGuardFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WireClient NewClient() => new(
        new WebSocketWireTransportFactory(env.Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-budget", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
        TimeProvider.System);

    /// <summary>Sends <paramref name="text"/> mentioning the lane's agent as the owner. Returns when the server has accepted it.</summary>
    private async Task SendAsync(EndToEndFixture.Lane lane, string text)
    {
        var client = NewClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, text, [lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    private async Task<long> AgentMessagesAsync(EndToEndFixture.Lane lane)
    {
        await using var cmd = env.Db.CreateCommand("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2");
        cmd.Parameters.AddWithValue(lane.GcId);
        cmd.Parameters.AddWithValue(lane.AgentId);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Waits until the agent has posted <paramref name="count"/> messages in its lane GC.</summary>
    private async Task<bool> AgentHasPostedAsync(EndToEndFixture.Lane lane, long count, TimeSpan within)
    {
        var until = DateTimeOffset.UtcNow + within;
        while (DateTimeOffset.UtcNow < until)
        {
            if (await AgentMessagesAsync(lane) >= count)
                return true;
            await Task.Delay(300, Ct);
        }

        return false;
    }

    private async Task<long> SpentAsync(Guid agent)
    {
        await using var cmd = env.Db.CreateCommand("SELECT coalesce(sum(tokens), 0)::bigint FROM agent_token_spend WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(agent.ToString("D"));
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Waits for the quota-stop notice in the lane's GC and returns how many there are (the notice is visible chat, doc 06).</summary>
    private async Task<long> QuotaNoticesAsync(EndToEndFixture.Lane lane, TimeSpan within)
    {
        var until = DateTimeOffset.UtcNow + within;
        long count = 0;
        while (DateTimeOffset.UtcNow < until)
        {
            await using var cmd = env.Db.CreateCommand("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND payload::text LIKE '%agent_quota_reached%'");
            cmd.Parameters.AddWithValue(lane.GcId);
            count = (long)(await cmd.ExecuteScalarAsync(Ct))!;
            if (count > 0)
                return count;
            await Task.Delay(300, Ct);
        }

        return count;
    }

    private int ModelCallsFor(string marker) => env.Model.Requests.Count(r => r.LastUserMessage.Contains(marker, StringComparison.Ordinal));

    [Fact]
    public async Task An_agent_whose_hourly_quota_is_used_up_is_not_woken_and_its_mention_stays_unanswered()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("budget-wake");

        await SendAsync(lane, "quota-one please");
        Assert.True(await AgentHasPostedAsync(lane, 1, TimeSpan.FromSeconds(60)), "the first call fits the quota");
        await SendAsync(lane, "quota-two please");
        Assert.True(await AgentHasPostedAsync(lane, 2, TimeSpan.FromSeconds(60)), "the second call fits too: 19 used, room for one more token");

        // 38 tokens are booked against a limit of 30: the quota is used up.
        Assert.Equal(2L * BudgetGuardFixture.TokensPerCall, await SpentAsync(lane.AgentId));
        await SendAsync(lane, "quota-three please");

        Assert.False(await AgentHasPostedAsync(lane, 3, TimeSpan.FromSeconds(12)), "a third answer would be spending past the cap");
        Assert.Equal(0, ModelCallsFor("quota-three"));
        Assert.Equal(2L * BudgetGuardFixture.TokensPerCall, await SpentAsync(lane.AgentId));
        Assert.Contains("TokenBudgetWakeGate", env.Host.Log, StringComparison.Ordinal);

        // The stop is not silent: one readable notice in the agent's GC, however many wake passes found the quota used up.
        Assert.Equal(1L, await QuotaNoticesAsync(lane, TimeSpan.FromSeconds(15)));
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(1L, await QuotaNoticesAsync(lane, TimeSpan.FromSeconds(1)));
        await using var text = env.Db.CreateCommand("SELECT payload::text FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND payload::text LIKE '%agent_quota_reached%'");
        text.Parameters.AddWithValue(lane.GcId);
        var payload = (string)(await text.ExecuteScalarAsync(Ct))!;
        Assert.Contains("hour token quota is used up", payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_call_that_starts_inside_the_quota_is_booked_in_full_and_the_next_one_is_refused()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("budget-turn");
        // 29 of 30 tokens already spent this hour: room for one more token, so the turn may start, and the call overshoots the cap by 18.
        await using (var seed = env.Db.CreateCommand("INSERT INTO agent_token_spend (agent_id, at, tokens) VALUES ($1, now(), 29)"))
        {
            seed.Parameters.AddWithValue(lane.AgentId.ToString("D"));
            await seed.ExecuteNonQueryAsync(Ct);
        }

        await SendAsync(lane, "overshoot-one please");
        Assert.True(await AgentHasPostedAsync(lane, 1, TimeSpan.FromSeconds(60)), "the answer to a call already paid for is delivered");
        Assert.Equal(29L + BudgetGuardFixture.TokensPerCall, await SpentAsync(lane.AgentId));

        await SendAsync(lane, "overshoot-two please");

        Assert.False(await AgentHasPostedAsync(lane, 2, TimeSpan.FromSeconds(12)));
        Assert.Equal(0, ModelCallsFor("overshoot-two"));
        Assert.Equal(1L, await QuotaNoticesAsync(lane, TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public async Task Two_agents_that_keep_mentioning_each_other_are_stopped_by_the_ping_pong_guard_and_sent_to_the_psych_ward()
    {
        env.RequireRunning();
        var a = EndToEndFixture.LaneOf("guard-a");
        var b = EndToEndFixture.LaneOf("guard-b");
        env.Model.AddScript("zzA-start", "@guardb zzB-ping");
        env.Model.AddScript("zzB-ping", "@guarda zzA-pong");
        env.Model.AddScript("zzA-pong", "@guardb zzB-ping");

        await SendAsync(a, "zzA-start go");

        // The guard trips on the fourth alternating message: it is refused, written to guard_event, noticed in the GC and sent to the ward.
        var tripped = false;
        for (var attempt = 0; attempt < 240 && !tripped; attempt++)
        {
            await using var cmd = env.Db.CreateCommand("SELECT count(*) FROM guard_event WHERE gc_id = $1 AND kind = 'ping_pong'");
            cmd.Parameters.AddWithValue(a.GcId);
            tripped = (long)(await cmd.ExecuteScalarAsync(Ct))! > 0;
            if (!tripped)
                await Task.Delay(500, Ct);
        }

        Assert.True(tripped, "no ping_pong guard_event row. Host log:\n" + env.Host.Log);

        await using (var notice = env.Db.CreateCommand("SELECT count(*) FROM gc_message WHERE gc_id = $1"))
        {
            notice.Parameters.AddWithValue(a.GcId);
            var before = (long)(await notice.ExecuteScalarAsync(Ct))!;
            await Task.Delay(TimeSpan.FromSeconds(8), Ct);
            Assert.Equal(before, (long)(await notice.ExecuteScalarAsync(Ct))!);
        }

        await using (var system = env.Db.CreateCommand("SELECT count(*) FROM gc_event WHERE gc_id = $1 AND kind = 'system' AND payload::text LIKE '%loop_guard_tripped%'"))
        {
            system.Parameters.AddWithValue(a.GcId);
            Assert.True((long)(await system.ExecuteScalarAsync(Ct))! >= 1, "no loop_guard_tripped notice in the GC");
        }

        await using (var ward = env.Db.CreateCommand("SELECT count(DISTINCT agent_id) FROM ward_stay WHERE trigger = 'loop_guard' AND agent_id = ANY($1)"))
        {
            ward.Parameters.AddWithValue(new[] { a.AgentId, b.AgentId });
            Assert.Equal(2L, (long)(await ward.ExecuteScalarAsync(Ct))!);
        }
    }
}
