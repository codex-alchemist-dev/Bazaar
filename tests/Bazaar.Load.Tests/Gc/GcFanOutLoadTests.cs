using System.Collections.Concurrent;
using System.Diagnostics;
using Bazaar.Contracts.Gc;
using Bazaar.Load.Tests.Support;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Tests.Gc;
using Npgsql;

namespace Bazaar.Load.Tests.Gc;

/// <summary>
/// Load and chaos for GC append and NOTIFY fan-out (doc 01, doc 04) on real PostgreSQL: the real log writer, the post-commit
/// notifier and the single LISTEN connection with one all-GC subscriber, the way the wire dispatcher consumes them.
/// </summary>
[Collection(SerialLoadRun.Name)]
public sealed class GcFanOutLoadTests(GcDb db) : IClassFixture<GcDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static GcListenerOptions FastListener => new(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1));

    private const double _memoryBoundMib = 256;

    /// <summary>An all-GC subscriber: records when each (gc, seq) was first seen, rereading heads from the log after a resync.</summary>
    private sealed class FanOutObserver : IAsyncDisposable
    {
        private readonly GcNotifyListener _listener;
        private readonly NpgsqlDataSource _dataSource;
        private readonly IReadOnlyCollection<Guid> _gcs;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly ConcurrentDictionary<Guid, long> _seen = new();
        private readonly ConcurrentDictionary<(Guid, long), long> _firstSeenAt = new();
        private int _resyncs;

        public FanOutObserver(GcNotifyListener listener, NpgsqlDataSource dataSource, IReadOnlyCollection<Guid> gcs)
        {
            _listener = listener;
            _dataSource = dataSource;
            _gcs = gcs;
            var subscription = listener.Subscribe();
            _loop = Task.Run(() => RunAsync(subscription));
        }

        public int Resyncs => Volatile.Read(ref _resyncs);

        public long Head(Guid gc) => _seen.GetValueOrDefault(gc);

        public long? FirstSeenAt(Guid gc, long seq) => _firstSeenAt.TryGetValue((gc, seq), out var t) ? t : null;

        private async Task RunAsync(GcWakeSubscription subscription)
        {
            using (subscription)
            {
                try
                {
                    while (!_stop.IsCancellationRequested)
                    {
                        var wake = await subscription.WaitAsync(TimeSpan.FromSeconds(1), _listener.Time, _stop.Token);
                        if (wake is null)
                            continue;
                        var now = Stopwatch.GetTimestamp();
                        if (wake.Resync)
                        {
                            Interlocked.Increment(ref _resyncs);
                            foreach (var (gc, head) in await ReadHeadsAsync())
                                Observe(gc, head, now);
                        }

                        foreach (var (gc, head) in wake.Heads)
                            Observe(gc, head, now);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private void Observe(Guid gc, long head, long at)
        {
            var from = _seen.GetValueOrDefault(gc);
            if (head <= from)
                return;
            _seen[gc] = head;
            for (var s = from + 1; s <= head; s++)
                _firstSeenAt.TryAdd((gc, s), at);
        }

        private async Task<List<(Guid, long)>> ReadHeadsAsync()
        {
            var heads = new List<(Guid, long)>();
            for (var attempt = 0; attempt < 20 && !_stop.IsCancellationRequested; attempt++)
            {
                try
                {
                    await using var cmd = _dataSource.CreateCommand("SELECT gc_id, head_seq FROM gc WHERE gc_id = ANY($1)");
                    cmd.Parameters.Add(new NpgsqlParameter { Value = _gcs.ToArray() });
                    await using var reader = await cmd.ExecuteReaderAsync(_stop.Token);
                    while (await reader.ReadAsync(_stop.Token))
                        heads.Add((reader.GetGuid(0), reader.GetInt64(1)));
                    return heads;
                }
                catch (Exception ex) when (ex is NpgsqlException or System.IO.IOException)
                {
                    heads.Clear();
                    await Task.Delay(50, _stop.Token);
                }
            }

            return heads;
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop;
            _stop.Dispose();
        }
    }

    private static async Task<AppendResult> AppendWithRetryAsync(GcLogWriter writer, Guid gc, string key, int attempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await writer.AppendAsync(GcTestData.System(gc, key), Ct);
            }
            catch (Exception ex) when (attempt < attempts && ex is NpgsqlException or System.IO.IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The connection was killed under this append; the idempotency key makes the retry safe.
                await Task.Delay(20 * attempt, Ct);
            }
        }
    }

    private async Task AssertGapFreeAsync(Guid gc, long expected)
    {
        Assert.Equal(expected, await db.ScalarAsync<long>("SELECT head_seq FROM gc WHERE gc_id = $1", gc));
        Assert.Equal(expected, await db.ScalarAsync<long>("SELECT count(*) FROM gc_event WHERE gc_id = $1", gc));
        Assert.Equal(expected, await db.ScalarAsync<long>("SELECT count(DISTINCT seq) FROM gc_event WHERE gc_id = $1 AND seq BETWEEN 1 AND $2", gc, expected));
    }

    [Fact]
    public async Task Ten_times_the_message_rate_across_the_intended_GCs_fans_out_gap_free_within_the_latency_bound()
    {
        GcTestSkip.WithoutDatabase();
        var gcs = await Task.WhenAll(Enumerable.Range(0, LoadProfile.IntendedGcs).Select(_ => db.CreateGcAsync()));
        var perSecond = LoadProfile.Tenfold(LoadProfile.IntendedMessagesPerSecond);
        const int seconds = 4;
        var total = perSecond * seconds;
        var memory = MemoryWatch.Start();
        await using var notifier = new CoalescingGcNotifier(db.DataSource);
        await notifier.StartAsync(Ct);
        await using var listener = new GcNotifyListener(db.DataSource, FastListener);
        await listener.StartAsync(Ct);
        await listener.WaitUntilListeningAsync(Ct);
        await using var observer = new FanOutObserver(listener, db.DataSource, gcs);
        var writer = new GcLogWriter(db.DataSource, notifier);

        var startedAt = new ConcurrentDictionary<(Guid, long), long>();
        var appendMs = new LatencySamples();
        var perGc = gcs.ToDictionary(g => g, _ => 0L);
        var gap = TimeSpan.FromSeconds(1.0 / perSecond);
        var pacer = Stopwatch.StartNew();
        var inFlight = new List<Task>(total);
        for (var i = 0; i < total; i++)
        {
            var due = gap * i;
            if (pacer.Elapsed < due)
                await Task.Delay(due - pacer.Elapsed, Ct);
            var gc = gcs[i % gcs.Length];
            var key = $"m{i}";
            inFlight.Add(Task.Run(async () =>
            {
                var begin = Stopwatch.GetTimestamp();
                var result = await writer.AppendAsync(GcTestData.System(gc, key), Ct);
                appendMs.Add(Stopwatch.GetElapsedTime(begin));
                startedAt[(gc, result.Seq)] = begin;
            }, Ct));
            perGc[gc]++;
        }

        await Task.WhenAll(inFlight);
        var allSeen = await Probe.UntilAsync(() => gcs.All(g => observer.Head(g) == perGc[g]), TimeSpan.FromSeconds(10), Ct);

        // Append-to-subscriber latency, measured from the moment each append started (so it includes the append itself).
        var fanOut = new LatencySamples();
        foreach (var ((gc, seq), begin) in startedAt)
            if (observer.FirstSeenAt(gc, seq) is { } seen)
                fanOut.Add(Stopwatch.GetElapsedTime(begin, seen));

        TestContext.Current.SendDiagnosticMessage($"{perSecond} msg/s x {seconds}s over {gcs.Length} GCs; {appendMs.Summary("append")}; {fanOut.Summary("append-to-subscriber")}; {notifier.FlushCount} notify flushes");
        Assert.True(allSeen, "the subscriber never saw every GC's head");
        foreach (var gc in gcs)
            await AssertGapFreeAsync(gc, perGc[gc]);
        Assert.True(appendMs.Percentile(0.99) < 2000, appendMs.Summary("append p99 over 2 s"));
        Assert.True(fanOut.Percentile(0.99) < 3000, fanOut.Summary("append-to-subscriber p99 over 3 s"));
        Assert.True(notifier.FlushCount <= total, $"{notifier.FlushCount} notify flushes for {total} appends: the notifier did not coalesce");
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB");
    }

    [Fact]
    public async Task Every_agent_answering_at_once_ten_times_over_keeps_one_GC_gap_free()
    {
        GcTestSkip.WithoutDatabase();
        var gc = await db.CreateGcAsync();
        var burst = LoadProfile.Tenfold(LoadProfile.Agents); // 200 simultaneous appends to one GC
        await using var notifier = new CoalescingGcNotifier(db.DataSource);
        await notifier.StartAsync(Ct);
        await using var listener = new GcNotifyListener(db.DataSource, FastListener);
        await listener.StartAsync(Ct);
        await listener.WaitUntilListeningAsync(Ct);
        await using var observer = new FanOutObserver(listener, db.DataSource, [gc]);
        var writer = new GcLogWriter(db.DataSource, notifier);
        var samples = new LatencySamples();

        var results = await Task.WhenAll(Enumerable.Range(0, burst).Select(i => Task.Run(async () =>
        {
            var begin = Stopwatch.GetTimestamp();
            var r = await writer.AppendAsync(GcTestData.System(gc, $"burst{i}"), Ct);
            samples.Add(Stopwatch.GetElapsedTime(begin));
            return r;
        }, Ct)));

        Assert.Equal(Enumerable.Range(1, burst).Select(i => (long)i), results.Select(r => r.Seq).Order());
        await AssertGapFreeAsync(gc, burst);
        Assert.True(await Probe.UntilAsync(() => observer.Head(gc) == burst, TimeSpan.FromSeconds(10), Ct), "the subscriber never saw the final head");
        TestContext.Current.SendDiagnosticMessage(samples.Summary($"{burst} concurrent appends to one GC"));
        Assert.True(samples.Percentile(1) < 10_000, samples.Summary("slowest append over 10 s"));
    }

    [Fact]
    public async Task Killing_every_database_connection_during_writes_loses_no_message_and_fan_out_recovers()
    {
        GcTestSkip.WithoutDatabase();
        var gcs = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => db.CreateGcAsync()));
        const int perGc = 60;
        await using var notifier = new CoalescingGcNotifier(db.DataSource);
        await notifier.StartAsync(Ct);
        await using var listener = new GcNotifyListener(db.DataSource, FastListener);
        await listener.StartAsync(Ct);
        await listener.WaitUntilListeningAsync(Ct);
        await using var observer = new FanOutObserver(listener, db.DataSource, gcs);
        var writer = new GcLogWriter(db.DataSource, notifier);
        using var chaosStop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var kills = 0;

        // The chaos loop terminates every other backend of this database (the writers' pooled connections and the LISTEN one) every 150 ms.
        var chaos = Task.Run(async () =>
        {
            await using var killerSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.ConnectionString) { Pooling = false }.ConnectionString);
            await using var killer = await killerSource.OpenConnectionAsync(Ct);
            while (!chaosStop.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(150, chaosStop.Token);
                    await using var cmd = new NpgsqlCommand("SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()", killer);
                    kills += Convert.ToInt32(await cmd.ExecuteScalarAsync(chaosStop.Token), System.Globalization.CultureInfo.InvariantCulture);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }, Ct);

        var committed = new ConcurrentDictionary<Guid, long>();
        await Task.WhenAll(gcs.Select(gc => Task.Run(async () =>
        {
            for (var i = 0; i < perGc; i++)
            {
                await AppendWithRetryAsync(writer, gc, $"k{i}", attempts: 50);
                committed.AddOrUpdate(gc, 1, (_, n) => n + 1);
                await Task.Delay(10, Ct);
            }
        }, Ct)));
        await chaosStop.CancelAsync();
        await chaos;

        TestContext.Current.SendDiagnosticMessage($"{kills} backends killed; listener reconnected {listener.ReconnectCount} times; {observer.Resyncs} resyncs");
        Assert.True(kills > 0, "the chaos loop never killed a connection, so nothing was proven");
        foreach (var gc in gcs)
        {
            Assert.Equal(perGc, committed[gc]);
            await AssertGapFreeAsync(gc, perGc);
        }

        Assert.True(listener.ReconnectCount >= 1, "the LISTEN connection was never killed");
        Assert.True(await Probe.UntilAsync(() => gcs.All(g => observer.Head(g) == perGc), TimeSpan.FromSeconds(15), Ct), "the subscriber did not converge on every head after the reconnects");
    }

    [Fact]
    [Trait("Category", "Soak")]
    public async Task Soak_sustained_ten_times_message_rate_keeps_latency_and_memory_flat()
    {
        LoadProfile.RequireSoak();
        GcTestSkip.WithoutDatabase();
        var gcs = await Task.WhenAll(Enumerable.Range(0, LoadProfile.IntendedGcs).Select(_ => db.CreateGcAsync()));
        var perSecond = LoadProfile.Tenfold(LoadProfile.IntendedMessagesPerSecond);
        await using var notifier = new CoalescingGcNotifier(db.DataSource);
        await notifier.StartAsync(Ct);
        await using var listener = new GcNotifyListener(db.DataSource, FastListener);
        await listener.StartAsync(Ct);
        await listener.WaitUntilListeningAsync(Ct);
        await using var observer = new FanOutObserver(listener, db.DataSource, gcs);
        var writer = new GcLogWriter(db.DataSource, notifier);
        var memory = MemoryWatch.Start();
        var perGc = gcs.ToDictionary(g => g, _ => 0L);
        var clock = Stopwatch.StartNew();
        var window = new LatencySamples();
        var i = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(LoadProfile.SoakSeconds))
        {
            var batch = Enumerable.Range(0, perSecond).Select(n => (gc: gcs[(i + n) % gcs.Length], key: $"s{i + n}")).ToList();
            i += perSecond;
            var begin = Stopwatch.GetTimestamp();
            await Task.WhenAll(batch.Select(m => Task.Run(() => writer.AppendAsync(GcTestData.System(m.gc, m.key), Ct), Ct)));
            foreach (var m in batch)
                perGc[m.gc]++;
            window.Add(Stopwatch.GetElapsedTime(begin));
            var rest = TimeSpan.FromSeconds(1) - Stopwatch.GetElapsedTime(begin);
            if (rest > TimeSpan.Zero)
                await Task.Delay(rest, Ct);
        }

        Assert.True(await Probe.UntilAsync(() => gcs.All(g => observer.Head(g) == perGc[g]), TimeSpan.FromSeconds(30), Ct));
        foreach (var gc in gcs)
            await AssertGapFreeAsync(gc, perGc[gc]);
        Assert.True(window.Percentile(0.99) < 2000, window.Summary("one-second batch p99 over 2 s"));
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB over {LoadProfile.SoakSeconds}s");
    }
}
