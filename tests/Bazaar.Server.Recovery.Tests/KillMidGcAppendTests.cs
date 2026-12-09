using System.Collections.Concurrent;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Recovery.Tests.Rig;
using Cdax.Testing;

namespace Bazaar.Server.Recovery.Tests;

/// <summary>
/// Doc 01 and doc 04 (the GC log is append-only with a gap-free per-GC <c>n</c>; a retried send returns the original event), doc 02
/// (a client resends unanswered requests with the same id after a reconnect; the server answers once). A client sends a burst of
/// messages, the host is killed with sends in flight, the host starts again on the same port, and the client finds it by itself.
/// Afterwards every message is in the log exactly once, every acknowledged send kept its sequence number, and the log has no hole.
/// The kill point is drawn from a seed, so a failure replays with <c>BAZAAR_TEST_SEED</c> (the variable <see cref="TestSeed.EnvironmentVariable"/> names).
/// </summary>
public sealed class KillMidGcAppendTests
{
    private const int _messageCount = 60;
    private const int _inFlight = 2;

    public static TheoryData<ulong> Seeds => new() { 1UL, 2UL, 3UL };

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task A_kill_with_sends_in_flight_loses_nothing_duplicates_nothing_and_leaves_no_gap(ulong seedValue)
    {
        var seed = new TestSeed(seedValue);
        try
        {
            await RunAsync(seed);
        }
        catch
        {
            Console.Error.WriteLine($"Bazaar test failed: seed={seed}. Replay with {TestSeed.EnvironmentVariable}={seed}.");
            throw;
        }
    }

    /// <summary>The control: the same burst with no kill. It shows a failure in the kill runs comes from the kill.</summary>
    [Fact]
    public async Task The_same_burst_with_no_kill_is_acknowledged_once_and_gap_free()
    {
        var seed = new TestSeed(1UL);
        await RunAsync(seed, kill: false);
    }

    private static async Task RunAsync(TestSeed seed, bool kill = true)
    {
        await using var rig = new RecoveryRig();
        await rig.InitializeAsync();
        try
        {
            await RunCoreAsync(rig, seed, kill);
        }
        catch
        {
            rig.DumpHostLog();
            throw;
        }
    }

    private static async Task RunCoreAsync(RecoveryRig rig, TestSeed seed, bool kill)
    {
        var ct = TestContext.Current.CancellationToken;
        using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
        all.CancelAfter(TimeSpan.FromSeconds(150));

        var draw = new DeterministicIds(seed);
        var killAfterAcks = 3 + draw.NextInt(_messageCount - 20);
        var port = rig.Host.Port;

        var client = rig.NewClient();
        var run = client.RunAsync(all.Token);
        var acks = new ConcurrentDictionary<int, long>();
        var refused = new ConcurrentDictionary<int, string>();
        var gate = new SemaphoreSlim(_inFlight);
        var senders = Enumerable.Range(0, _messageCount).Select(i => Task.Run(async () =>
        {
            await gate.WaitAsync(all.Token);
            try
            {
                var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(RecoveryRig.GcId, $"rig-append-{i}", null, null), all.Token);
                acks[i] = sent.N;
            }
            catch (WireRequestException ex)
            {
                // A refused send is a failure now: the server no longer answers with an internal error under concurrent sends.
                refused[i] = ex.Message;
            }
            finally
            {
                gate.Release();
            }
        }, CancellationToken.None)).ToArray();

        await rig.UntilAsync(() => Task.FromResult(acks.Count >= killAfterAcks || acks.Count + refused.Count >= _messageCount), $"{killAfterAcks} sends acknowledged before the kill", TimeSpan.FromSeconds(60));
        var ackedBeforeKill = acks.Count;
        if (kill)
        {
            await rig.Host.KillAsync();
            await rig.StartHostAsync(ct, samePort: port);
        }

        await Task.WhenAll(senders).WaitAsync(TimeSpan.FromSeconds(120), ct);
        await all.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        // Exactly once: every send was acknowledged, each is in the log once, at the n the sender was told.
        Assert.True(refused.IsEmpty, $"{refused.Count} sends were refused: {string.Join("; ", refused.Values.Distinct())}");
        var rows = new Dictionary<string, List<long>>();
        await using (var cmd = rig.Db.CreateCommand("SELECT m.first_seq, v.body_ct FROM gc_message m JOIN gc_message_version v USING (gc_id, message_id) WHERE m.gc_id = $1 AND m.author_id = $2 AND v.version = 1"))
        {
            cmd.Parameters.AddWithValue(RecoveryRig.GcId);
            cmd.Parameters.AddWithValue(RecoveryRig.OwnerId);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                // Bodies are sealed per person (doc 04), so the text is not in the row; the sender's n is the identity checked below.
                rows.TryAdd(reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture), []);
            }
        }

        var inLog = await rig.ScalarAsync<long>("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", RecoveryRig.GcId, RecoveryRig.OwnerId);
        Assert.Equal(inLog, rows.Count);
        Assert.True(inLog <= _messageCount, $"{inLog} messages in the log for {_messageCount} sends: a send was applied twice");
        Assert.All(acks, kv => Assert.True(rows.ContainsKey(kv.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)), $"acknowledged send {kv.Key} (n={kv.Value}) is not in the log"));
        Assert.Equal(acks.Count, acks.Values.Distinct().Count());
        Assert.Equal(_messageCount, acks.Count);
        Assert.Equal(_messageCount, inLog);
        await rig.AssertGapFreeAsync(RecoveryRig.GcId);
        Assert.True(ackedBeforeKill >= Math.Min(killAfterAcks, acks.Count));
    }
}
