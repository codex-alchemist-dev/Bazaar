using System.Diagnostics;
using System.Runtime.CompilerServices;
using Bazaar.Contracts.Gateway;
using Bazaar.Load.Tests.Support;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Tests.Gateway.Pipeline;

namespace Bazaar.Load.Tests.Gateway;

/// <summary>
/// Load and chaos for the model gateway pipeline (doc 05): 10x the intended calls in flight against flaky, slow, dropping and
/// stalled fake upstreams. Whatever the upstreams do, every call ends with one terminal event, every attempt that reached an
/// adapter writes exactly one usage row, and a caller who cancels is released at once.
/// </summary>
[Collection(SerialLoadRun.Name)]
public sealed class GatewayLoadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const double _memoryBoundMib = 128;

    /// <summary>What one upstream call does.</summary>
    private enum Behaviour
    {
        Reply,
        RateLimited,
        DropBeforeContent,
        DropAfterContent,
        Stall,
    }

    /// <summary>An upstream whose behaviour per call is decided by <paramref name="plan"/>, with a real delay before it answers.</summary>
    private sealed class PlannedAdapter(Func<int, Behaviour> plan, TimeSpan latency) : IModelAdapter
    {
        private int _calls;
        private int _inFlight;
        private int _peakInFlight;

        public int Calls => Volatile.Read(ref _calls);

        public int PeakInFlight => Volatile.Read(ref _peakInFlight);

        public AdapterKind Kind => AdapterKind.OpenAiChat;

        public async IAsyncEnumerable<ModelEvent> StreamAsync(ProviderEndpoint endpoint, ModelRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            var n = Interlocked.Increment(ref _calls);
            var now = Interlocked.Increment(ref _inFlight);
            int peak;
            while (now > (peak = Volatile.Read(ref _peakInFlight)) && Interlocked.CompareExchange(ref _peakInFlight, now, peak) != peak)
            {
            }

            try
            {
                var behaviour = plan(n);
                if (behaviour == Behaviour.Stall)
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    yield break;
                }

                await Task.Delay(latency, ct);
                switch (behaviour)
                {
                    case Behaviour.RateLimited:
                        yield return new ModelEvent.Failure("rate_limited", "The upstream returned 429.", 1);
                        yield break;
                    case Behaviour.DropBeforeContent:
                        yield return new ModelEvent.Failure("stream_dropped", "The connection dropped.");
                        yield break;
                    case Behaviour.DropAfterContent:
                        yield return new ModelEvent.TextDelta("partial ");
                        yield return new ModelEvent.Failure("stream_dropped", "The connection dropped.");
                        yield break;
                    default:
                        yield return new ModelEvent.TextDelta("hello");
                        yield return new ModelEvent.UsageReported(new GatewayTokenUsage(10, 0, 0, 0, 5, 0));
                        yield return new ModelEvent.Done(StopReason.EndTurn, "m");
                        break;
                }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    private static GatewayHarness Harness(IModelAdapter a, IModelAdapter b)
    {
        var h = new GatewayHarness(breakerThreshold: 1_000_000);
        h.Adapters["a"] = a;
        h.Adapters["b"] = b;
        return h;
    }

    private static async Task<(List<ModelEvent> Events, TimeSpan Elapsed)> RunAsync(Bazaar.Server.Gateway.Pipeline.ModelGateway gateway, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var events = await GatewayHarness.CollectAsync(gateway.CallAsync(GatewayHarness.Request(), ct), ct);
        return (events, watch.Elapsed);
    }

    [Fact]
    public async Task Ten_times_the_calls_in_flight_against_a_flaky_slow_upstream_all_finish_and_every_attempt_is_billed_once()
    {
        var flaky = new PlannedAdapter(n => n % 3 == 0 ? Behaviour.RateLimited : n % 7 == 0 ? Behaviour.DropBeforeContent : Behaviour.Reply, TimeSpan.FromMilliseconds(40));
        var steady = new PlannedAdapter(_ => Behaviour.Reply, TimeSpan.FromMilliseconds(20));
        var h = Harness(flaky, steady);
        var gateway = h.Gateway();
        var inFlight = LoadProfile.Tenfold(LoadProfile.IntendedModelCallsInFlight);
        const int waves = 5;
        var memory = MemoryWatch.Start();
        var samples = new LatencySamples();
        var allEvents = new List<List<ModelEvent>>();

        for (var wave = 0; wave < waves; wave++)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, inFlight).Select(_ => Task.Run(() => RunAsync(gateway, Ct), Ct)));
            foreach (var (events, elapsed) in results)
            {
                samples.Add(elapsed);
                allEvents.Add(events);
            }
        }

        TestContext.Current.SendDiagnosticMessage($"{inFlight} in flight x {waves} waves; {samples.Summary("call")}; flaky {flaky.Calls} calls (peak {flaky.PeakInFlight}), steady {steady.Calls} calls (peak {steady.PeakInFlight})");
        Assert.Equal(inFlight * waves, allEvents.Count);
        Assert.All(allEvents, events =>
        {
            Assert.IsType<ModelEvent.Done>(events[^1]);
            Assert.Single(events, e => e is ModelEvent.Done or ModelEvent.Failure);
        });
        Assert.Equal(flaky.Calls + steady.Calls, h.Usage.Records.Count);
        Assert.Empty(h.InternalErrors);
        Assert.True(samples.Percentile(0.99) < 2000, samples.Summary("call p99 over 2 s"));
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB");
    }

    [Fact]
    public async Task A_stream_that_drops_after_content_ends_the_call_with_one_failure_and_never_replays_to_the_next_candidate()
    {
        var dropping = new PlannedAdapter(_ => Behaviour.DropAfterContent, TimeSpan.FromMilliseconds(10));
        var steady = new PlannedAdapter(_ => Behaviour.Reply, TimeSpan.FromMilliseconds(10));
        var h = Harness(dropping, steady);
        var gateway = h.Gateway();
        var calls = LoadProfile.Tenfold(LoadProfile.IntendedModelCallsInFlight);

        var results = await Task.WhenAll(Enumerable.Range(0, calls).Select(_ => Task.Run(() => RunAsync(gateway, Ct), Ct)));

        // Fallback after content would repeat words the caller already saw.
        Assert.All(results, r =>
        {
            var failure = Assert.IsType<ModelEvent.Failure>(r.Events[^1]);
            Assert.Equal("stream_dropped", failure.Code);
            Assert.Single(r.Events, e => e is ModelEvent.TextDelta);
        });
        Assert.Equal(0, steady.Calls);
        Assert.Equal(calls, h.Usage.Records.Count);
    }

    [Fact]
    public async Task Callers_that_cancel_during_a_stalled_upstream_are_released_at_once_with_no_call_left_running()
    {
        var stalled = new PlannedAdapter(_ => Behaviour.Stall, TimeSpan.Zero);
        var steady = new PlannedAdapter(_ => Behaviour.Reply, TimeSpan.Zero);
        var h = Harness(stalled, steady);
        var gateway = h.Gateway();
        var calls = LoadProfile.Tenfold(LoadProfile.IntendedModelCallsInFlight);
        var memory = MemoryWatch.Start();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = Enumerable.Range(0, calls).Select(_ => Task.Run(async () =>
        {
            try
            {
                await foreach (var _ in gateway.CallAsync(GatewayHarness.Request(), cts.Token))
                {
                }

                return false;
            }
            catch (OperationCanceledException)
            {
                return true;
            }
        }, Ct)).ToArray();

        Assert.True(await Probe.UntilAsync(() => stalled.PeakInFlight == calls, TimeSpan.FromSeconds(10), Ct), "not every call reached the stalled upstream");
        var cancelled = Stopwatch.StartNew();
        await cts.CancelAsync();
        var outcomes = await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        TestContext.Current.SendDiagnosticMessage($"{calls} stalled calls released {cancelled.ElapsedMilliseconds} ms after cancel");
        Assert.All(outcomes, cancelledOk => Assert.True(cancelledOk));
        Assert.True(cancelled.Elapsed < TimeSpan.FromSeconds(2), $"release took {cancelled.ElapsedMilliseconds} ms");
        Assert.Equal(calls, h.Usage.Records.Count); // each attempt that reached the adapter is billed once, also when the caller cancels
        Assert.Equal(0, steady.Calls);
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB");
    }

    // Known defect (verified: the call is only released when the guard token fires). The gateway has no first-event or idle timeout of
    // its own, so an adapter that never answers holds the call until the caller cancels. Explicit: run with `-explicit only`; drop
    // Explicit when a stall timeout lands.
    [Fact(Explicit = true)]
    [Trait("Category", "KnownDefect")]
    public async Task A_stalled_upstream_is_abandoned_for_the_next_candidate_within_a_bound()
    {
        var stalled = new PlannedAdapter(_ => Behaviour.Stall, TimeSpan.Zero);
        var steady = new PlannedAdapter(_ => Behaviour.Reply, TimeSpan.Zero);
        var h = Harness(stalled, steady);
        var gateway = h.Gateway();
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        guard.CancelAfter(TimeSpan.FromSeconds(30));

        var (events, elapsed) = await RunAsync(gateway, guard.Token);

        Assert.IsType<ModelEvent.Done>(events[^1]);
        Assert.True(elapsed < TimeSpan.FromSeconds(30), $"fallback took {elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    [Trait("Category", "Soak")]
    public async Task Soak_sustained_ten_times_load_against_flaky_upstreams_keeps_latency_and_memory_flat()
    {
        LoadProfile.RequireSoak();
        var flaky = new PlannedAdapter(n => n % 5 == 0 ? Behaviour.RateLimited : n % 11 == 0 ? Behaviour.DropBeforeContent : Behaviour.Reply, TimeSpan.FromMilliseconds(30));
        var steady = new PlannedAdapter(_ => Behaviour.Reply, TimeSpan.FromMilliseconds(15));
        var h = Harness(flaky, steady);
        var gateway = h.Gateway();
        var inFlight = LoadProfile.Tenfold(LoadProfile.IntendedModelCallsInFlight);
        var memory = MemoryWatch.Start();
        var clock = Stopwatch.StartNew();
        var rounds = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(LoadProfile.SoakSeconds))
        {
            var samples = new LatencySamples();
            var results = await Task.WhenAll(Enumerable.Range(0, inFlight).Select(_ => Task.Run(() => RunAsync(gateway, Ct), Ct)));
            foreach (var (events, elapsed) in results)
            {
                Assert.IsType<ModelEvent.Done>(events[^1]);
                samples.Add(elapsed);
            }

            Assert.True(samples.Percentile(0.99) < 2000, $"round {rounds}: {samples.Summary("call")}");
            rounds++;
        }

        Assert.Equal(flaky.Calls + steady.Calls, h.Usage.Records.Count);
        Assert.True(memory.GrowthMib() < _memoryBoundMib * 4, $"after {rounds} rounds managed memory grew {memory.GrowthMib():F1} MiB (the in-memory usage rows are included)");
    }
}
