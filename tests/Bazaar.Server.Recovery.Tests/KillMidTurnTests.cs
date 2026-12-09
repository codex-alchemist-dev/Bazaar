using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Recovery.Tests.Rig;

namespace Bazaar.Server.Recovery.Tests;

/// <summary>
/// Doc 03 "Testing" (kill test) and the NUC acceptance line "a kill mid-turn recovers the turn once"; doc 06 "Concurrency and recovery".
/// The host is killed while the agent's model call is open, started again, and the turn must resume once, with one reply and no
/// duplicate side effect. Lease expiry is made to happen by moving the lease's expiry into the past in the database, which is the
/// clock the lease uses (GAPS.md, row 1: the lease length is not an operator setting).
/// </summary>
public sealed class KillMidTurnTests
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
    public async Task A_kill_while_the_model_call_is_open_resumes_the_turn_once_after_the_lease_expires()
    {
        await using var rig = new RecoveryRig();
        await rig.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        const string marker = "rig-mid-turn-1";
        rig.Model.HoldFirstCall(marker);

        await SendMentionAsync(rig, $"Please answer {marker}.", ct);
        await rig.Model.WaitUntilHeldAsync(marker, ct);

        // Mid-turn: one running turn, its model step pending, the agent's lease held, nothing posted yet.
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM turn WHERE agent_id = $1 AND status = 'running'", RecoveryRig.AgentId));
        Assert.Equal(1, await rig.ScalarAsync<long>(
            "SELECT count(*) FROM turn_step s JOIN turn t USING (turn_id) WHERE t.agent_id = $1 AND s.kind = 'model' AND s.status = 'pending'", RecoveryRig.AgentId));
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM agent_lease WHERE agent_id = $1 AND expires_at > now()", RecoveryRig.AgentId));
        Assert.Equal(0, await AgentRepliesAsync(rig));

        await rig.Host.KillAsync();
        await rig.ExecuteAsync("UPDATE agent_lease SET expires_at = now() - interval '1 second' WHERE agent_id = $1", RecoveryRig.AgentId);
        await rig.StartHostAsync(ct);

        // The startup sweep ran before ready: the dead turn is abandoned, its model step abandoned (a model call is safe to re-issue), the lease gone.
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM turn WHERE agent_id = $1 AND status = 'abandoned'", RecoveryRig.AgentId));
        Assert.Equal(1, await rig.ScalarAsync<long>(
            "SELECT count(*) FROM turn_step s JOIN turn t USING (turn_id) WHERE t.agent_id = $1 AND s.kind = 'model' AND s.status = 'abandoned'", RecoveryRig.AgentId));

        await rig.UntilAsync(async () => await AgentRepliesAsync(rig) >= 1, "the agent's reply after the restart", _wait);
        await rig.UntilAsync(async () => await rig.ScalarAsync<long>("SELECT count(*) FROM turn WHERE agent_id = $1 AND status = 'completed'", RecoveryRig.AgentId) == 1,
            "the resumed turn completes", _wait);

        // Once: a quiet period after the reply shows no second reply, no second resumed turn and no third model call.
        await Task.Delay(TimeSpan.FromSeconds(6), ct);
        Assert.Equal(1, await AgentRepliesAsync(rig));
        Assert.Equal(2, await rig.ScalarAsync<long>("SELECT count(*) FROM turn WHERE agent_id = $1", RecoveryRig.AgentId));
        Assert.Equal(2, rig.Model.CallsFor(marker));
        Assert.Equal(1, await rig.ScalarAsync<long>(
            "SELECT count(*) FROM gc_message_version v JOIN gc_message m USING (gc_id, message_id) WHERE m.gc_id = $1 AND m.author_id = $2", RecoveryRig.GcId, RecoveryRig.AgentId));
        await rig.AssertGapFreeAsync(RecoveryRig.GcId);
    }

    [Fact]
    public async Task A_restart_before_the_lease_expires_does_not_touch_the_live_lease_or_post_a_reply()
    {
        await using var rig = new RecoveryRig();
        await rig.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        const string marker = "rig-mid-turn-2";
        rig.Model.HoldFirstCall(marker);

        await SendMentionAsync(rig, $"Please answer {marker}.", ct);
        await rig.Model.WaitUntilHeldAsync(marker, ct);
        var holder = await rig.ScalarAsync<string>("SELECT holder FROM agent_lease WHERE agent_id = $1", RecoveryRig.AgentId);

        await rig.KillAndRestartAsync(ct);

        // The sweep takes only expired leases (doc 06): a lease still inside its term belongs to a holder that may be alive, so it stays.
        Assert.Equal(holder, await rig.ScalarAsync<string>("SELECT holder FROM agent_lease WHERE agent_id = $1", RecoveryRig.AgentId));
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM turn WHERE agent_id = $1 AND status = 'running'", RecoveryRig.AgentId));
        await Task.Delay(TimeSpan.FromSeconds(6), ct);
        Assert.Equal(0, await AgentRepliesAsync(rig));
        Assert.Equal(1, rig.Model.CallsFor(marker));
    }

    /// <summary>
    /// Gap (GAPS.md row 4): doc 06 has the <c>agent.lease_recovery</c> job pick up leases that expire after the startup sweep, but no host
    /// registers its handler. So a host restarted inside the lease term leaves the dead turn running after the lease runs out, and the
    /// agent stays silent until the next restart. This test states what happens today; when the handler is wired it fails, and the row goes.
    /// </summary>
    [Fact]
    public async Task Gap_a_lease_that_expires_after_the_startup_sweep_is_not_recovered_until_the_next_restart()
    {
        await using var rig = new RecoveryRig();
        await rig.InitializeAsync();
        var ct = TestContext.Current.CancellationToken;
        const string marker = "rig-mid-turn-3";
        rig.Model.HoldFirstCall(marker);

        await SendMentionAsync(rig, $"Please answer {marker}.", ct);
        await rig.Model.WaitUntilHeldAsync(marker, ct);
        await rig.KillAndRestartAsync(ct);
        await rig.ExecuteAsync("UPDATE agent_lease SET expires_at = now() - interval '1 second' WHERE agent_id = $1", RecoveryRig.AgentId);

        await Task.Delay(TimeSpan.FromSeconds(25), ct);
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM turn WHERE agent_id = $1 AND status = 'running'", RecoveryRig.AgentId));
        Assert.Equal(0, await AgentRepliesAsync(rig));

        // The next restart's startup sweep does recover it, which is the doc 06 contract the job is meant to give without a restart.
        await rig.KillAndRestartAsync(ct);
        await rig.UntilAsync(async () => await AgentRepliesAsync(rig) >= 1, "the reply after the second restart", _wait);
    }
}
