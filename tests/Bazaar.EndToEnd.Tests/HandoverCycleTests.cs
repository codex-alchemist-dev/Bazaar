using System.Collections.Concurrent;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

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

    private static async Task<bool> WaitAsync(Func<bool> condition, TimeSpan timeout)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < until)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(250, Ct);
        }

        return condition();
    }

    [Fact]
    public async Task The_shift_start_posts_a_daily_plan_and_the_shift_end_posts_a_handover_note_in_the_cards_gc()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("handover-cycle");
        var seen = new ConcurrentQueue<WireGcMessage>();
        var client = NewClient(env);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMinutes(8));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);
        var reader = Task.Run(async () =>
        {
            try
            {
                await foreach (var message in client.Messages.ReadAllAsync(cts.Token))
                {
                    seen.Enqueue(message);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, Ct);

        // A mention before the shift queues (the agent is resting) and is answered once, after the shift opens.
        const string question = "Handover cycle question, asked before the shift.";
        Assert.True(DateTimeOffset.UtcNow < env.ShiftStart.AddSeconds(-15), "The shift opened before the test could start; rerun.");
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(lane.GcId, question, [lane.AgentId], null), cts.Token);
        Assert.True(sent.N >= 1);

        // The daily plan: posted by the system, not by the agent, once, in the GC the card was asked for in, after the shift opened.
        Assert.True(await WaitAsync(() => seen.Any(m => m.Text.StartsWith("Daily plan for ", StringComparison.Ordinal)), (env.ShiftStart - DateTimeOffset.UtcNow) + _grace), "No daily plan arrived after the shift opened.");
        var plan = seen.First(m => m.Text.StartsWith("Daily plan for ", StringComparison.Ordinal));
        Assert.NotEqual(lane.AgentId, plan.AuthorId);
        Assert.True(plan.Ts >= env.ShiftStart.AddSeconds(-1), "The plan was posted before the shift opened.");
        Assert.Contains($"\"{HandoverCycleFixture.CardTitle}\" (In progress, card {env.CardId:D})", plan.Text, StringComparison.Ordinal);
        Assert.Contains($"Start with: continue \"{HandoverCycleFixture.CardTitle}\"", plan.Text, StringComparison.Ordinal);

        // The queued mention is answered exactly once.
        Assert.True(await WaitAsync(() => seen.Any(m => m.AuthorId == lane.AgentId), _grace), "The agent did not answer the mention queued before the shift.");

        // The handover note: after the shift end, once the drain finished, still in the same GC, with the card and the not-done line.
        Assert.True(await WaitAsync(() => seen.Any(m => m.Text.StartsWith("Handover note for ", StringComparison.Ordinal)), (env.ShiftEnd - DateTimeOffset.UtcNow) + _grace), "No handover note arrived after the shift ended.");
        var note = seen.First(m => m.Text.StartsWith("Handover note for ", StringComparison.Ordinal));
        Assert.NotEqual(lane.AgentId, note.AuthorId);
        Assert.True(note.Ts >= env.ShiftEnd.AddSeconds(-1), "The note was posted before the shift ended.");
        Assert.Contains($"\"{HandoverCycleFixture.CardTitle}\" (In progress, card {env.CardId:D})", note.Text, StringComparison.Ordinal);
        Assert.Contains("0 item(s) still pending", note.Text, StringComparison.Ordinal);
        Assert.EndsWith(Bazaar.Server.WorkLife.Handover.HandoverText.NotDoneLine, note.Text, StringComparison.Ordinal);

        // Once each, and the agent rests after the note.
        await Task.Delay(TimeSpan.FromSeconds(10), Ct);
        Assert.Single(seen, m => m.Text.StartsWith("Daily plan for ", StringComparison.Ordinal));
        Assert.Single(seen, m => m.Text.StartsWith("Handover note for ", StringComparison.Ordinal));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", lane.GcId, lane.AgentId));
        Assert.Equal("off", await AvailabilityAsync(lane.AgentId));

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
        await reader;
    }

    private async Task<string> AvailabilityAsync(Guid agentId)
    {
        await using var cmd = env.Db.CreateCommand("SELECT state FROM availability WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(agentId);
        return ((string?)await cmd.ExecuteScalarAsync(Ct) ?? "none").ToLowerInvariant();
    }
}
