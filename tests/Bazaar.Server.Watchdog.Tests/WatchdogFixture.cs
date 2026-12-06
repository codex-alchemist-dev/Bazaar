using Cdax.Core;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>A registry, detector and recording sink on a fake clock. No test here waits on wall time.</summary>
internal sealed class WatchdogFixture
{
    public WatchdogFixture(WatchdogOptions? options = null, IEnumerable<IKickListener>? listeners = null)
    {
        Options = options ?? new WatchdogOptions();
        Clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        Registry = new WatchdogRegistry(Clock, Options, listeners);
        Detector = new WatchdogDetector(Registry, [Sink], Clock, Options);
    }

    public WatchdogOptions Options { get; }

    public FakeTimeProvider Clock { get; }

    public RecordingSink Sink { get; } = new();

    public WatchdogRegistry Registry { get; }

    public WatchdogDetector Detector { get; }

    public static Principal Operator { get; } = Principal.User("dom");

    public void Register(string service = "turn-runner", string module = "agents", int? interval = null, int? timeout = null, bool critical = false) =>
        Registry.Register(new WatchedServiceDescriptor(service, module, KickIntervalSeconds: interval, TimeoutSeconds: timeout, Critical: critical));

    public void Advance(int seconds) => Clock.Advance(TimeSpan.FromSeconds(seconds));

    public WatchdogState State(string service = "turn-runner", string instance = "i1") => Detector.State(service, instance);

    public async Task<IReadOnlyList<WatchdogEvent>> TickAsync()
    {
        var before = Sink.Events.Count;
        await Detector.TickAsync(CancellationToken.None);
        return [.. Sink.Events.Skip(before)];
    }
}

internal sealed class RecordingSink : IWatchdogEventSink
{
    public List<WatchdogEvent> Events { get; } = [];

    public ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct)
    {
        Events.Add(evt);
        return ValueTask.CompletedTask;
    }
}
