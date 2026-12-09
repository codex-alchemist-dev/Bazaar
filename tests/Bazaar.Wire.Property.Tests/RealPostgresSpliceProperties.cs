using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Tests.Gc;
using Bazaar.Server.Wire.Sync;
using Cdax.Testing;

namespace Bazaar.WireProperties;

/// <summary>
/// Seeded property for the <c>(n, ev)</c> cursor replay, the replay-to-live splice, de-duplication and reconnects (docs/design/02
/// "Subscriptions": appends during replay give no gap or duplicate; docs/design/34, test-plan work package 10), run on real PostgreSQL:
/// the real log writer, stream source, NOTIFY listener, dispatcher and subscription engine. Two writers append and edit while one
/// subscriber replays and goes live, and a second subscriber drops mid-stream and resubscribes from the cursor it had reached.
/// Page size, live buffer, preload, edit mix, interleaving and the drop point all come from the seed.
/// </summary>
public sealed class RealPostgresSpliceProperties(GcDb db) : IClassFixture<GcDb>
{
    private static readonly Guid _owner = new("00000000-0000-7000-8000-0000000000aa");
    private static readonly Guid _author = new("00000000-0000-7000-8000-0000000000bb");
    private static GcListenerOptions FastListener => new(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1));

    [Fact]
    public async Task Appends_edits_and_a_reconnect_splice_with_no_gap_no_duplicate_and_no_loss()
    {
        GcTestSkip.WithoutDatabase();
        foreach (var seed in PropertySeeds.All())
        {
            try
            {
                await OneRoundAsync(seed, TestContext.Current.CancellationToken);
            }
            catch
            {
                Console.Error.WriteLine($"Bazaar test failed: seed={seed}. Replay with {TestSeed.EnvironmentVariable}={seed}.");
                throw;
            }
        }
    }

    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    private sealed record Op(bool Edit, int Pick, bool Yield);

    private async Task OneRoundAsync(TestSeed seed, CancellationToken ct)
    {
        var draw = new DeterministicIds(seed);
        var gc = await db.CreateGcAsync();
        var options = new SyncOptions
        {
            ReplayPageSize = 1 + draw.NextInt(11),
            LiveBufferMax = 1 + draw.NextInt(19),
            ReplayCutoffEntries = 100_000,
        };
        var preload = draw.NextInt(30);
        var scripts = Enumerable.Range(0, 2).Select(_ =>
        {
            var length = 15 + draw.NextInt(50);
            return Enumerable.Range(0, length).Select(_ => new Op(draw.NextInt(4) == 0, draw.NextInt(1 << 20), draw.NextInt(3) == 0)).ToArray();
        }).ToArray();
        var firstConnectSpins = draw.NextInt(30);
        var dropAfterSpins = 5 + draw.NextInt(60);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(120));
        var source = new PgGcStreamSource(db.DataSource, new PlaintextGcBodyCodec());
        await using var notifier = new CoalescingGcNotifier(db.DataSource);
        await notifier.StartAsync(stop.Token);
        await using var listener = new GcNotifyListener(db.DataSource, FastListener);
        await listener.StartAsync(stop.Token);
        await listener.WaitUntilListeningAsync(stop.Token);
        using var dispatcher = new GcDispatcher(source, options);
        var pump = Task.Run(() => dispatcher.RunAsync(new GcNotificationSource(listener, TimeSpan.FromSeconds(1)), TimeSpan.FromSeconds(2), stop.Token), CancellationToken.None);
        var engine = new SubscriptionEngine(source, new GcStreamAccessPolicy(new GcReadAccess(db.DataSource)), dispatcher, options);
        var writer = new GcLogWriter(db.DataSource, notifier);

        // The text each message ends with, kept by the writers, so "nothing is lost" checks content and not only ids.
        var finalText = new System.Collections.Concurrent.ConcurrentDictionary<Guid, string>();

        async Task<Guid> AppendAsync(string key, string text)
        {
            var result = await Retry.AsyncCall(() => writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Human, _author, SourceTrust.MemberHuman, key) { Message = Body(text) }, ct), ct);
            finalText[result.MessageId!.Value] = text;
            return result.MessageId.Value;
        }

        var mine = new List<Guid>[] { [], [] };
        for (var i = 0; i < preload; i++)
        {
            mine[i % 2].Add(await AppendAsync($"pre-{i}", $"p{i}"));
        }

        var writers = Enumerable.Range(0, 2).Select(w => Task.Run(async () =>
        {
            var versions = mine[w].ToDictionary(id => id, _ => 1);
            for (var i = 0; i < scripts[w].Length; i++)
            {
                var op = scripts[w][i];
                if (op.Edit && mine[w].Count > 0)
                {
                    // Each writer edits only its own messages, so the version it asks for is the next one.
                    var id = mine[w][op.Pick % mine[w].Count];
                    var version = ++versions[id];
                    var text = $"e{w}-{i}";
                    await Retry.AsyncCall(() => writer.AppendAsync(new AppendRequest(gc, GcEventKinds.MessageEdit, AuthorKind.Human, _author, SourceTrust.MemberHuman, $"edit-{w}-{i}")
                    {
                        MessageId = id,
                        Version = version,
                        Message = Body(text),
                    }, ct), ct);
                    finalText[id] = text;
                }
                else
                {
                    var id = await AppendAsync($"a-{w}-{i}", $"a{w}-{i}");
                    mine[w].Add(id);
                    versions[id] = 1;
                }

                if (op.Yield)
                {
                    await Task.Yield();
                }
            }
        }, CancellationToken.None)).ToArray();

        // Subscriber one replays from the start and splices to live while the writers run.
        var first = new CollectingOutbound();
        using var firstSession = engine.CreateSession(_owner, PrincipalKind.Owner, CollectingOutbound.Codec, first);
        for (var spins = firstConnectSpins; spins > 0; spins--) await Task.Yield();
        await SubscribeAsync(firstSession, gc, 0, 0, ct);

        // A client that is told it lagged resubscribes from its cursor (doc 02: "which is how a client recovers from lagged").
        var resubscribes = 0;
        using var watchStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var watcher = Task.Run(async () =>
        {
            try
            {
                while (!watchStop.IsCancellationRequested)
                {
                    if (first.LaggedCount > resubscribes)
                    {
                        resubscribes = first.LaggedCount;
                        var seen = first.Messages;
                        await SubscribeAsync(firstSession, gc, seen.Count == 0 ? 0 : seen.Max(m => m.N), seen.Count == 0 ? 0 : seen.Max(m => m.Ev), watchStop.Token);
                    }

                    await Task.Delay(10, watchStop.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);

        // Subscriber two connects, drops after a while, and resubscribes from the cursor it reached (a reconnect).
        var second = new CollectingOutbound();
        using var secondSession = engine.CreateSession(_owner, PrincipalKind.Owner, CollectingOutbound.Codec, second);
        await SubscribeAsync(secondSession, gc, 0, 0, ct);
        for (var spins = dropAfterSpins; spins > 0; spins--) await Task.Yield();
        secondSession.Unsubscribe([WireStreams.Gc(gc)]);
        var seenBeforeDrop = second.Messages;
        var cursor = (N: seenBeforeDrop.Count == 0 ? 0L : seenBeforeDrop.Max(m => m.N), Ev: seenBeforeDrop.Count == 0 ? 0L : seenBeforeDrop.Max(m => m.Ev));
        var resumed = new CollectingOutbound();
        using var resumedSession = engine.CreateSession(_owner, PrincipalKind.Owner, CollectingOutbound.Codec, resumed);
        await SubscribeAsync(resumedSession, gc, cursor.N, cursor.Ev, ct);

        await Task.WhenAll(writers);
        var final = await Retry.AsyncCall(async () => await source.ReadAsync(gc, 0, 0, 0, 100_000, ct), ct);
        var finalEv = final.Count == 0 ? 0 : final.Max(m => m.Ev);
        await WaitAsync(() => finalEv == 0 || (first.Messages.Count > 0 && first.Messages.Max(m => m.Ev) == finalEv),
            () => $"subscriber one reaches the final ev {finalEv} (it has {first.Messages.Count} messages, max ev {(first.Messages.Count == 0 ? 0 : first.Messages.Max(m => m.Ev))}, lagged {first.LaggedCount}, dispatcher task {pump.Status} {pump.Exception?.GetBaseException().GetType().Name}, active feeds {dispatcher.ActiveFeeds}, frames {first.Frames.Count}, page {options.ReplayPageSize}, buffer {options.LiveBufferMax})", stop.Token);
        await WaitAsync(() => finalEv <= cursor.Ev || (resumed.Messages.Count > 0 && resumed.Messages.Max(m => m.Ev) == finalEv), () => "the resumed subscriber reaches the final ev", stop.Token);
        await watchStop.CancelAsync();
        await watcher;
        await stop.CancelAsync();
        try { await pump; } catch (OperationCanceledException) { }

        // The log itself: gap-free sequence, contiguous versions.
        var head = await Retry.AsyncCall(() => db.ScalarAsync<long>("SELECT head_seq FROM gc WHERE gc_id = $1", gc), CancellationToken.None);
        Assert.Equal(head, await Retry.AsyncCall(() => db.ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1", gc), CancellationToken.None));
        Assert.Equal(head, await Retry.AsyncCall(() => db.ScalarAsync<long>("SELECT count(DISTINCT seq) FROM gc_event WHERE gc_id = $1 AND seq BETWEEN 1 AND $2", gc, head), CancellationToken.None));
        Assert.Equal(0L, await Retry.AsyncCall(() => db.ScalarAsync<long>(
            "SELECT count(*) FROM (SELECT message_id FROM gc_message_version WHERE gc_id = $1 GROUP BY message_id HAVING count(*) <> max(version) OR min(version) <> 1) bad", gc), CancellationToken.None));

        AssertStreamIsClean(first.Messages, finalEv);
        AssertConverges(final, finalText, first.Messages);

        // The resumed subscriber got only what its cursor lacked, once each, in order.
        var resumedMessages = resumed.Messages;
        AssertStreamIsClean(resumedMessages, finalEv);
        Assert.All(resumedMessages, m => Assert.True(m.N > cursor.N || m.Ev > cursor.Ev, $"resumed stream re-sent ev {m.Ev} (n {m.N}) at or before cursor ({cursor.N}, {cursor.Ev})"));

        // Dropped session plus resumed session together lose nothing.
        AssertConverges(final, finalText, [.. seenBeforeDrop, .. resumedMessages]);
    }

    private static async Task SubscribeAsync(SubscriptionSession session, Guid gc, long after, long editAfter, CancellationToken ct)
    {
        var outcome = await session.SubscribeAsync(new Subscribe([new StreamCursor(WireStreams.Gc(gc), after, editAfter)]), ct);
        Assert.All(outcome.Result.Results, s => Assert.Equal("ok", s.Status));
        await outcome.StartAsync();
    }

    private static void AssertStreamIsClean(IReadOnlyList<WireGcMessage> received, long finalEv)
    {
        Assert.Equal(received.Select(m => m.Ev).Distinct().Count(), received.Count);
        Assert.Equal(received.OrderBy(m => m.Ev).Select(m => m.Ev), received.Select(m => m.Ev));
        Assert.All(received, m => Assert.InRange(m.Ev, 1, finalEv));
    }

    private static void AssertConverges(IReadOnlyList<WireGcMessage> final, System.Collections.Concurrent.ConcurrentDictionary<Guid, string> finalText, IReadOnlyList<WireGcMessage> received)
    {
        var latest = received.GroupBy(m => m.MessageId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Ev).Last());
        Assert.Equal(final.Count, latest.Count);
        foreach (var current in final)
        {
            Assert.Equal(current.Ev, latest[current.MessageId].Ev);
            Assert.Equal(finalText[current.MessageId], latest[current.MessageId].Text);
        }
    }

    private static async Task WaitAsync(Func<bool> condition, Func<string> what, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Not reached: " + what());
            await Task.Delay(10, ct);
        }
    }
}
