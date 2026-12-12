using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Work hours and rest on the real host (docs/design/09 "Behaviour and edge cases" and "Testing", docs/design/34 "Whole-install soak"): the shipped schedule
/// logic with a shift that starts a few minutes after the host is seeded and a curfew a few minutes later (UTC), real Postgres, the real shift scheduler,
/// resting service and wake loop, and a stub model. One test walks the whole day in order, because the phases share the clock; it takes about nine minutes.
/// The model replies to every call, so "the agent answered" and "the model was called" are the same fact.
/// </summary>
public sealed class ShiftWindowTests(ShiftWindowFixture env) : IClassFixture<ShiftWindowFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly EndToEndFixture.Lane _lane = EndToEndFixture.LaneOf("smoke-answer");

    private async Task SendAsync(string text)
    {
        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-shift", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + _lane.GcId.ToString("D"), cts.Token);
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(_lane.GcId, text, [_lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(_lane.AgentId);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private Task<long> PendingItemsAsync() => ScalarAsync("SELECT count(*) FROM inbox_item WHERE agent_id = $1 AND state = 'pending'");

    private Task<long> AnswersAsync() => ScalarAsync("SELECT count(*) FROM gc_message WHERE author_id = $1");

    private async Task<string> StateAsync()
    {
        await using var cmd = env.Db.CreateCommand("SELECT state FROM agent WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(_lane.AgentId);
        return (string)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private async Task<DateTimeOffset> LastAnswerAtAsync()
    {
        await using var cmd = env.Db.CreateCommand(
            "SELECT max(v.created_at) FROM gc_message_version v JOIN gc_message m ON m.gc_id = v.gc_id AND m.message_id = v.message_id WHERE m.author_id = $1");
        cmd.Parameters.AddWithValue(_lane.AgentId);
        return new DateTimeOffset(DateTime.SpecifyKind((DateTime)(await cmd.ExecuteScalarAsync(Ct))!, DateTimeKind.Utc));
    }

    private int ModelCallsFor(string marker) => env.Model.Requests.Count(r => r.LastUserMessage.Contains(marker, StringComparison.Ordinal));

    private static async Task DelayUntilAsync(DateTimeOffset when)
    {
        var wait = when - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.Zero) await Task.Delay(wait, Ct);
    }

    private async Task<bool> WaitForAnswersAsync(long count, TimeSpan within)
    {
        var until = DateTimeOffset.UtcNow + within;
        while (DateTimeOffset.UtcNow < until)
        {
            if (await AnswersAsync() >= count) return true;
            await Task.Delay(500, Ct);
        }

        return false;
    }

    [Fact]
    public async Task An_agent_works_only_inside_its_shift_keeps_what_arrives_while_resting_and_survives_a_restart_in_curfew()
    {
        env.RequireRunning();
        Assert.SkipWhen(env.TooCloseToMidnight, "The window would cross midnight UTC; run again after 00:00.");

        // Phase 1: before the shift. The mention is kept, nothing is spent, the agent rests.
        Assert.True(DateTimeOffset.UtcNow < env.ShiftStart.AddSeconds(-30), "The host took too long to start; the pre-shift phase has no room.");
        await SendAsync("early-bird please");
        await DelayUntilAsync(env.ShiftStart.AddSeconds(-15));
        Assert.Equal(0, ModelCallsFor("early-bird"));
        Assert.Empty(env.Model.Requests);
        Assert.Equal(0, await AnswersAsync());
        Assert.True(await PendingItemsAsync() >= 1, "the mention stays pending while the agent is off shift");
        Assert.Equal("resting", await StateAsync());

        // Phase 2: the shift starts. The kept mention is answered, and not before the start.
        Assert.True(await WaitForAnswersAsync(1, TimeSpan.FromSeconds(75)), "the first wake comes after the shift starts");
        Assert.True(await LastAnswerAtAsync() >= env.ShiftStart, "the answer was written before the shift started");
        Assert.Equal(1, ModelCallsFor("early-bird"));
        Assert.Equal(0, await PendingItemsAsync());
        Assert.Equal("active", await StateAsync());
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        var answersBeforeCurfew = await AnswersAsync();

        // Phase 3: the curfew starts. A mention that arrives during it waits, also across a hard host restart.
        await DelayUntilAsync(env.CurfewStart.AddSeconds(10));
        Assert.Equal("resting", await StateAsync());
        await SendAsync("night-owl please");
        await Task.Delay(TimeSpan.FromSeconds(8), Ct);
        Assert.Equal(0, ModelCallsFor("night-owl"));
        Assert.True(await PendingItemsAsync() >= 1);

        await env.RestartHostAsync(Ct);
        Assert.True(DateTimeOffset.UtcNow < env.CurfewEnd.AddSeconds(-5), "the restart took the whole curfew; the rest phase has no room.");
        await Task.Delay(TimeSpan.FromSeconds(6), Ct);
        Assert.Equal(0, ModelCallsFor("night-owl"));
        Assert.True(await PendingItemsAsync() >= 1, "the pending mention survives the restart");
        Assert.Equal("resting", await StateAsync());

        // Phase 4: the curfew ends; the agent clocks back in on its own and answers.
        Assert.True(await WaitForAnswersAsync(answersBeforeCurfew + 1, TimeSpan.FromSeconds(150)), "the agent answers after the curfew with nobody poking it");
        var answeredAt = await LastAnswerAtAsync();
        Assert.True(answeredAt >= env.CurfewEnd, $"the answer was written at {answeredAt:HH:mm:ss.fff} before the curfew ended at {env.CurfewEnd:HH:mm:ss}; restarted host log:\n"
            + string.Join('\n', env.Host.Log.Split('\n').Where(l => l.Contains("Resting", StringComparison.Ordinal) || l.Contains("Active again", StringComparison.Ordinal) || l.Contains("ShiftScheduler", StringComparison.Ordinal))));
        Assert.Equal(1, ModelCallsFor("night-owl"));
        Assert.Equal(0, await PendingItemsAsync());
        Assert.Equal("active", await StateAsync());
    }
}
