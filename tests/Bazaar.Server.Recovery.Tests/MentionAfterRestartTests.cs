using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Recovery.Tests.Rig;

namespace Bazaar.Server.Recovery.Tests;

/// <summary>
/// Doc 06 "Wake model" (a mention wakes immediately) and "Turn loop" step 8 (an inbox item is done only after a final message).
/// A live run found an @mention sent right after a host restart marked done with no reply. The host is killed with nothing in
/// flight, started again, and a mention is sent the moment it is ready: the agent must answer it, and no mention row may be done
/// without a reply in the log.
/// </summary>
public sealed class MentionAfterRestartTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(90);

    private static async Task SendMentionAsync(RecoveryRig rig, string text, CancellationToken ct)
    {
        var client = rig.NewClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + RecoveryRig.GcId.ToString("D"), cts.Token);
        await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(RecoveryRig.GcId, text, [RecoveryRig.AgentId], null), cts.Token);
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    private static Task<long> AgentRepliesAsync(RecoveryRig rig) =>
        rig.ScalarAsync<long>("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", RecoveryRig.GcId, RecoveryRig.AgentId);

    [Fact]
    public async Task A_mention_sent_right_after_a_kill_and_restart_is_answered_and_never_done_without_a_reply()
    {
        await using var rig = new RecoveryRig(leaseSeconds: 15);
        await rig.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;

        // One answered mention first, so the restart follows real traffic, then a hard kill with nothing in flight.
        await SendMentionAsync(rig, "Before the restart, please answer rig-after-restart-0.", ct);
        await rig.UntilAsync(async () => await AgentRepliesAsync(rig) >= 1, "the first reply", _wait);
        await rig.KillAndRestartAsync(ct);

        await SendMentionAsync(rig, "Right after the restart, please answer rig-after-restart-1.", ct);
        await rig.UntilAsync(async () => await AgentRepliesAsync(rig) >= 2, "the reply to the mention sent right after the restart", _wait);

        // Every mention row that is done has a reply behind it, and none is left pending or claimed.
        await rig.UntilAsync(
            async () => await rig.ScalarAsync<long>("SELECT count(*) FROM inbox_item WHERE agent_id = $1 AND kind = 'mention' AND state <> 'done'", RecoveryRig.AgentId) == 0,
            "both mention rows done", _wait);
        Assert.Equal(2, await rig.ScalarAsync<long>("SELECT count(*) FROM inbox_item WHERE agent_id = $1 AND kind = 'mention' AND state = 'done'", RecoveryRig.AgentId));
        Assert.Equal(2, await AgentRepliesAsync(rig));
        Assert.Equal(2, await rig.ScalarAsync<long>("SELECT count(*) FROM turn WHERE agent_id = $1 AND status = 'completed'", RecoveryRig.AgentId));
        await rig.AssertGapFreeAsync(RecoveryRig.GcId);
    }
}
