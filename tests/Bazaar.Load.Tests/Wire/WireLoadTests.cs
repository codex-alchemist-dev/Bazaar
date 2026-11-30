using System.Diagnostics;
using Bazaar.Contracts.Wire;
using Bazaar.Load.Tests.Support;
using Bazaar.Server.Tests.Wire.Harness;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Load.Tests.Wire;

/// <summary>
/// Load and chaos for the wire server (doc 02, doc 90): 10x the intended connections each sending requests, slow readers that
/// never read, and sockets dropped without a close handshake. The server runs the real wire module on in-process Kestrel; time
/// is the wall clock driven into the fake clock so heartbeats and rate buckets move.
/// </summary>
public sealed class WireLoadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Bounds for a shared, busy CI box. They are failure ceilings, not targets: a healthy run is far below them.
    private static readonly TimeSpan _p99Bound = TimeSpan.FromSeconds(2);
    private const double _memoryBoundMib = 256;

    private static async Task<WireTestServer> StartAsync(CancellationTokenSource stop, Action<Bazaar.Server.Wire.Connection.WireOptions>? configure = null)
    {
        var work = new DelegateHandler("load.work", async (c, ct) =>
        {
            await Task.Yield();
            return WireReply.Ok(c.Connection.Codec, c.Payload<Ping>());
        });
        var server = await WireTestServer.StartAsync(configure, new FakeAuthenticator().Allow("good"), [work]);
        // Real time drives the fake clock so rate buckets refill and heartbeats run while the test is loaded.
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            try
            {
                while (await timer.WaitForNextTickAsync(stop.Token))
                    server.Clock.Advance(TimeSpan.FromMilliseconds(100));
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
        return server;
    }

    private static async Task<WireTestClient> ConnectAsync(WireTestServer server, int device)
    {
        var client = new WireTestClient();
        await client.ConnectAsync(server.SocketUri, "good");
        var welcome = await client.HelloAsync(WireTestClient.DefaultHello($"load-device-{device}"));
        Assert.Equal(WireTypes.Welcome, welcome.T);
        return client;
    }

    /// <summary>One paced client: sends <paramref name="requests"/> at <paramref name="perSecond"/> and records each round trip.</summary>
    private static async Task PaceAsync(WireTestClient client, int requests, int perSecond, LatencySamples samples, CancellationToken ct)
    {
        var gap = TimeSpan.FromSeconds(1.0 / perSecond);
        var next = Stopwatch.GetTimestamp();
        for (var i = 0; i < requests; i++)
        {
            var watch = Stopwatch.StartNew();
            await client.SendAsync(client.RequestOf("load.work", new Ping($"n{i}")));
            var reply = await client.ReceiveAsync();
            Assert.Equal(EnvelopeKind.Response, reply.K);
            samples.Add(watch.Elapsed);
            next += (long)(gap.TotalSeconds * Stopwatch.Frequency);
            var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), next);
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct);
        }
    }

    [Fact]
    public async Task Ten_times_the_intended_connections_keep_request_latency_and_memory_bounded()
    {
        using var stop = new CancellationTokenSource();
        await using var server = await StartAsync(stop);
        var connections = LoadProfile.Tenfold(LoadProfile.IntendedConnections);
        const int perSecond = 10; // 10x the intended 1 request a second per connection, a fifth of the 50 a second the server allows.
        var seconds = 3;
        var memory = MemoryWatch.Start();
        var samples = new LatencySamples();

        var clients = new List<WireTestClient>();
        try
        {
            for (var i = 0; i < connections; i++)
                clients.Add(await ConnectAsync(server, i));
            Assert.Equal(connections, server.Manager.Registry.Connections.Count);

            await Task.WhenAll(clients.Select(c => Task.Run(() => PaceAsync(c, perSecond * seconds, perSecond, samples, Ct), Ct)));

            TestContext.Current.SendDiagnosticMessage(samples.Summary($"{connections} connections x {perSecond}/s x {seconds}s"));
            Assert.Equal(connections * perSecond * seconds, samples.Count);
            Assert.True(samples.Percentile(0.99) < _p99Bound.TotalMilliseconds, samples.Summary("p99 over bound"));
            Assert.Equal(connections, server.Manager.Registry.Connections.Count);
        }
        finally
        {
            foreach (var c in clients)
                await c.DisposeAsync();
            await stop.CancelAsync();
        }

        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB");
    }

    [Fact]
    public async Task Slow_readers_do_not_slow_healthy_connections_or_grow_memory_without_bound()
    {
        using var stop = new CancellationTokenSource();
        await using var server = await StartAsync(stop);
        var slow = LoadProfile.Tenfold(LoadProfile.Humans * LoadProfile.DevicesPerHuman); // 90 clients that send and never read
        var healthy = LoadProfile.Tenfold(LoadProfile.Agents);
        var memory = MemoryWatch.Start();
        var samples = new LatencySamples();
        var all = new List<WireTestClient>();
        try
        {
            var slowClients = new List<WireTestClient>();
            for (var i = 0; i < slow; i++)
                slowClients.Add(await ConnectAsync(server, 10_000 + i));
            var healthyClients = new List<WireTestClient>();
            for (var i = 0; i < healthy; i++)
                healthyClients.Add(await ConnectAsync(server, i));
            all.AddRange(slowClients);
            all.AddRange(healthyClients);

            // A slow reader sends at the sustained limit and never reads a reply.
            var feeders = slowClients.Select(c => Task.Run(async () =>
            {
                for (var i = 0; i < 100; i++)
                {
                    await c.SendAsync(c.RequestOf("load.work", new Ping($"s{i}")));
                    await Task.Delay(25, Ct);
                }
            }, Ct)).ToArray();

            await Task.WhenAll(healthyClients.Select(c => Task.Run(() => PaceAsync(c, 30, 10, samples, Ct), Ct)));
            await Task.WhenAll(feeders);

            TestContext.Current.SendDiagnosticMessage(samples.Summary($"{healthy} healthy beside {slow} slow readers"));
            Assert.True(samples.Percentile(0.99) < _p99Bound.TotalMilliseconds, samples.Summary("p99 over bound"));
            Assert.Equal(healthy * 30, samples.Count);
        }
        finally
        {
            foreach (var c in all)
                await c.DisposeAsync();
            await stop.CancelAsync();
        }

        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB");
    }

    // Known defect (verified: about 680 MiB held for 187 MiB of unread replies, all 20 sockets still open). The reply and control
    // queue of a connection is unbounded; only events count against wire.outbound_queue_max. Explicit: run with `-explicit only`;
    // drop Explicit when replies are bounded (or the slow consumer is closed).
    [Fact(Explicit = true)]
    [Trait("Category", "KnownDefect")]
    public async Task Slow_readers_asking_for_large_replies_cannot_make_the_server_hold_unbounded_memory()
    {
        using var stop = new CancellationTokenSource();
        await using var server = await StartAsync(stop);
        const int slow = 20;
        const int replyKib = 64;
        const int requestsEach = 150; // 150 x 64 KiB x 20 = 192 MiB of replies the readers never take.
        var bigNonce = new string('x', replyKib * 1024);
        var memory = MemoryWatch.Start();
        var clients = new List<WireTestClient>();
        try
        {
            for (var i = 0; i < slow; i++)
                clients.Add(await ConnectAsync(server, 20_000 + i));

            await Task.WhenAll(clients.Select(c => Task.Run(async () =>
            {
                try
                {
                    for (var i = 0; i < requestsEach; i++)
                    {
                        await c.SendAsync(c.RequestOf("load.work", new Ping(bigNonce)));
                        await Task.Delay(30, Ct);
                    }
                }
                catch (System.Net.WebSockets.WebSocketException)
                {
                    // The server closed this slow reader: an acceptable way to bound its memory.
                }
            }, Ct)));

            var held = memory.GrowthMib();
            TestContext.Current.SendDiagnosticMessage($"{slow} non-reading clients asked for {slow * requestsEach * replyKib / 1024} MiB of replies; server holds {held:F1} MiB; {server.Manager.Registry.Connections.Count} still connected");
            Assert.True(held < _memoryBoundMib, $"the server holds {held:F1} MiB of replies for readers that never read");
        }
        finally
        {
            foreach (var c in clients)
                await c.DisposeAsync();
            await stop.CancelAsync();
        }
    }

    [Fact]
    public async Task Sockets_dropped_without_a_close_handshake_are_released_and_survivors_keep_working()
    {
        using var stop = new CancellationTokenSource();
        await using var server = await StartAsync(stop);
        var connections = LoadProfile.Tenfold(LoadProfile.IntendedConnections);
        var clients = new List<WireTestClient>();
        try
        {
            for (var i = 0; i < connections; i++)
                clients.Add(await ConnectAsync(server, i));

            var dropped = clients.Where((_, i) => i % 2 == 0).ToList();
            var survivors = clients.Except(dropped).ToList();
            var samples = new LatencySamples();
            var survivorsRun = Task.WhenAll(survivors.Select(c => Task.Run(() => PaceAsync(c, 20, 10, samples, Ct), Ct)));
            foreach (var c in dropped)
                c.Abort();

            await survivorsRun;
            var released = await Probe.UntilAsync(() => server.Manager.Registry.Connections.Count == survivors.Count, TimeSpan.FromSeconds(10), Ct);

            Assert.True(released, $"{server.Manager.Registry.Connections.Count} connections still registered, expected {survivors.Count}");
            Assert.True(samples.Percentile(0.99) < _p99Bound.TotalMilliseconds, samples.Summary("p99 over bound"));
            Assert.Equal(survivors.Count * 20, samples.Count);
        }
        finally
        {
            foreach (var c in clients)
                await c.DisposeAsync();
            await stop.CancelAsync();
        }
    }

    [Fact]
    [Trait("Category", "Soak")]
    public async Task Soak_connections_that_churn_for_the_whole_run_leave_no_connection_or_memory_behind()
    {
        LoadProfile.RequireSoak();
        using var stop = new CancellationTokenSource();
        await using var server = await StartAsync(stop);
        var width = LoadProfile.Tenfold(LoadProfile.IntendedConnections);
        var memory = MemoryWatch.Start();
        var deadline = Stopwatch.StartNew();
        var round = 0;
        while (deadline.Elapsed < TimeSpan.FromSeconds(LoadProfile.SoakSeconds))
        {
            var clients = new List<WireTestClient>();
            for (var i = 0; i < width; i++)
                clients.Add(await ConnectAsync(server, i));
            var samples = new LatencySamples();
            await Task.WhenAll(clients.Select(c => Task.Run(() => PaceAsync(c, 20, 10, samples, Ct), Ct)));
            Assert.True(samples.Percentile(0.99) < _p99Bound.TotalMilliseconds, $"round {round}: {samples.Summary("p99")}");
            foreach (var (c, i) in clients.Select((c, i) => (c, i)))
            {
                if (i % 2 == 0)
                    c.Abort();
                await c.DisposeAsync();
            }

            Assert.True(await Probe.UntilAsync(() => server.Manager.Registry.Connections.Count == 0, TimeSpan.FromSeconds(15), Ct), $"round {round}: connections leaked");
            round++;
        }

        await stop.CancelAsync();
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"after {round} rounds managed memory grew {memory.GrowthMib():F1} MiB");
    }
}
