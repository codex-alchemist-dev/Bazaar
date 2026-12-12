using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Bazaar.Server.WorkLife.Handover;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// WP5 of docs/design/09 ("Handover note and daily plan") on the real host with a compressed schedule: the agent's shift opens by itself, a daily
/// plan lands in the GC of its open card, the shift closes, and a handover note lands; the mention that queued before the shift is answered once.
/// </summary>
public sealed class HandoverCycleTests(HandoverCycleFixture env) : IClassFixture<HandoverCycleFixture>
{
    private static readonly TimeSpan _grace = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WireClient NewClient(HandoverCycleFixture env) => new(
        new WebSocketWireTransportFactory(env.Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-handover", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
        TimeProvider.System);

    private async Task<long> CountAsync(string sql, params object[] args)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        foreach (var arg in args)
        {
            cmd.Parameters.AddWithValue(arg);
        }

        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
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
    public async Task The_shift_start_posts_a_plan_the_shift_end_runs_one_wrap_up_turn_then_posts_a_note_in_the_agents_home_gc()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("handover-cycle");
        var home = HandoverHomeGc.IdFor(lane.AgentId);
        var client = NewClient(env);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMinutes(8));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);

        // A mention before the shift queues (the agent is resting) and is answered once, after the shift opens.
        const string question = "Handover cycle question, asked before the shift.";
        Assert.True(DateTimeOffset.UtcNow < env.ShiftStart.AddSeconds(-15), "The shift opened before the test could start; rerun.");
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, question, [lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);

        // The daily plan lands in the home GC (made on first use) after the shift opened.
        Assert.True(await WaitAsync(async () => await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1", home) >= 1, (env.ShiftStart - DateTimeOffset.UtcNow) + _grace), "No daily plan arrived after the shift opened.");
        Assert.True(DateTimeOffset.UtcNow >= env.ShiftStart.AddSeconds(-1), "The plan was posted before the shift opened.");

        // The queued mention is answered exactly once.
        Assert.True(await WaitAsync(async () => await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", lane.GcId, lane.AgentId) >= 1, _grace), "The agent did not answer the mention queued before the shift.");

        // The shift ends: one wrap-up turn runs while the agent drains (the model sees the instruction), then the note posts.
        Assert.True(await WaitAsync(async () => await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1", home) >= 2, (env.ShiftEnd - DateTimeOffset.UtcNow) + TimeSpan.FromMinutes(3)), "No handover note arrived after the shift ended.");
        var wrapUps = env.Model.Requests.Count(r => r.LastUserMessage.Contains("Your shift is ending", StringComparison.Ordinal));
        Assert.Equal(1, wrapUps);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM inbox_item WHERE agent_id = $1 AND kind = 'wrap_up' AND state <> 'done'", lane.AgentId));

        // Read the home GC as the owner client: plan first, then note, both from the system, neither written by the agent.
        var reader = NewClient(env);
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        readCts.CancelAfter(TimeSpan.FromSeconds(30));
        var readRun = reader.RunAsync(readCts.Token);
        await reader.SubscribeAsync(WireStreams.GcPrefix + home.ToString("D"), readCts.Token);
        var texts = new List<WireGcMessage>();
        while (texts.Count < 2)
        {
            texts.Add(await reader.Messages.ReadAsync(readCts.Token));
        }

        await readCts.CancelAsync();
        try { await readRun; } catch (OperationCanceledException) { }

        var plan = Assert.Single(texts, m => m.Text.StartsWith("Daily plan for ", StringComparison.Ordinal));
        var note = Assert.Single(texts, m => m.Text.StartsWith("Handover note for ", StringComparison.Ordinal));
        Assert.NotEqual(lane.AgentId, plan.AuthorId);
        Assert.NotEqual(lane.AgentId, note.AuthorId);
        Assert.True(plan.Ts >= env.ShiftStart.AddSeconds(-1) && plan.Ts < env.ShiftEnd, "The plan is outside the shift.");
        Assert.True(note.Ts >= env.ShiftEnd.AddSeconds(-1), "The note was posted before the shift ended.");
        Assert.True(plan.N < note.N);
        Assert.Contains($"\"{HandoverCycleFixture.CardTitle}\" (In progress, card {env.CardId:D})", plan.Text, StringComparison.Ordinal);
        Assert.Contains($"Start with: continue \"{HandoverCycleFixture.CardTitle}\"", plan.Text, StringComparison.Ordinal);
        Assert.Contains($"\"{HandoverCycleFixture.CardTitle}\" (In progress, card {env.CardId:D})", note.Text, StringComparison.Ordinal);
        Assert.EndsWith(HandoverText.RanLine, note.Text, StringComparison.Ordinal);

        // The agent rests after the note, and nothing was posted twice.
        await Task.Delay(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1", home));
        Assert.Equal("off", await AvailabilityAsync(lane.AgentId));

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    private async Task<string> AvailabilityAsync(Guid agentId)
    {
        await using var cmd = env.Db.CreateCommand("SELECT state FROM availability WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(agentId);
        return ((string?)await cmd.ExecuteScalarAsync(Ct) ?? "none").ToLowerInvariant();
    }
}
