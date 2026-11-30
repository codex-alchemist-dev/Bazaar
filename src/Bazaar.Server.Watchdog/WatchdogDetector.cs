using Cdax.Core;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// The silence detector (doc 75 section 5.2). <see cref="Check"/> is a pure view; <see cref="TickAsync"/> publishes one event per
/// transition (not per tick). It reads the registry and tells sinks. It never acts: there is no restart, kill or start here, and
/// <c>WatchdogArchitectureTests</c> keeps it that way. It watches itself: <see cref="LastCheckAt"/> is stamped by every successful
/// pass, and <see cref="IsStalled"/> is true once that is older than three check intervals.
/// </summary>
public sealed class WatchdogDetector : IWatchdogReader
{
    private static readonly Principal _watchdog = Principal.Service(WatchdogSettingNames.ModuleId);

    private readonly WatchdogRegistry _registry;
    private readonly IWatchdogEventSink[] _sinks;
    private readonly TimeProvider _clock;
    private readonly WatchdogOptions _options;
    private readonly DateTimeOffset _startedAt;
    private readonly object _gate = new();
    private readonly Dictionary<(string Service, string Instance), Liveness> _reported = [];
    private readonly HashSet<string> _unseenReported = new(StringComparer.Ordinal);
    private long _lastCheckTicks = long.MinValue;
    private long _sinkFailures;

    /// <summary>Creates a detector.</summary>
    public WatchdogDetector(WatchdogRegistry registry, IEnumerable<IWatchdogEventSink> sinks, TimeProvider clock, WatchdogOptions options)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _sinks = [.. sinks ?? []];
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _startedAt = clock.GetUtcNow();
    }

    /// <summary>When the last pass completed, or null before the first.</summary>
    public DateTimeOffset? LastCheckAt =>
        Interlocked.Read(ref _lastCheckTicks) is var ticks && ticks != long.MinValue ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    /// <summary>Events a sink threw on. They are counted, never rethrown.</summary>
    public long SinkFailures => Interlocked.Read(ref _sinkFailures);

    /// <summary>True when the detector has not completed a pass for more than three check intervals (doc 75 section 5.2).</summary>
    public bool IsStalled => _clock.GetUtcNow() - (LastCheckAt ?? _startedAt) > StallLimit;

    private TimeSpan StallLimit => TimeSpan.FromSeconds(3L * _options.CheckIntervalSeconds);

    /// <inheritdoc />
    public SilenceReport Check()
    {
        var now = _clock.GetUtcNow();
        return new SilenceReport(Evaluate(now), now);
    }

    /// <inheritdoc />
    public WatchdogState State(string serviceId, string instanceId)
    {
        var now = _clock.GetUtcNow();
        if (!_registry.TryGetService(serviceId, out var service) || service is null)
        {
            return new WatchdogState(serviceId, instanceId, Liveness.Unseen, null, string.Empty, 0, _options.TimeoutSeconds);
        }

        var match = service.Instances.FirstOrDefault(i => string.Equals(i.Key, instanceId, StringComparison.Ordinal));
        return match.Value is null
            ? new WatchdogState(serviceId, instanceId, Liveness.Unseen, null, string.Empty, 0, service.TimeoutSeconds)
            : Evaluate(service, match.Key, match.Value.Snapshot(), now);
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, IReadOnlyList<string>> FleetVersions()
    {
        var result = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var service in _registry.Services)
        {
            var versions = service.Instances
                .Select(i => i.Value.Snapshot().Version)
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (versions.Length > 0)
            {
                result[service.Descriptor.ServiceId] = versions;
            }
        }

        return result;
    }

    /// <summary>One detector pass: publish queued events, then one event per liveness transition. Stamps <see cref="LastCheckAt"/> on success.</summary>
    public async ValueTask TickAsync(CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var events = new List<WatchdogEvent>();

        if (LastCheckAt is { } last && now - last > StallLimit)
        {
            events.Add(new WatchdogEvent(
                WatchdogEventKinds.DetectorStalled, WatchdogSettingNames.ModuleId, null, null, (now - last).TotalSeconds, _watchdog, now));
        }

        _registry.DrainEvents(events);
        Transitions(now, events);

        foreach (var evt in events)
        {
            await PublishAsync(evt, ct).ConfigureAwait(false);
        }

        Interlocked.Exchange(ref _lastCheckTicks, now.UtcTicks);
    }

    private void Transitions(DateTimeOffset now, List<WatchdogEvent> events)
    {
        lock (_gate)
        {
            var seen = new HashSet<(string, string)>();
            foreach (var state in Evaluate(now))
            {
                if (state.InstanceId.Length == 0)
                {
                    UnseenTransition(state, now, events);
                    continue;
                }

                var key = (state.ServiceId, state.InstanceId);
                seen.Add(key);
                var before = _reported.GetValueOrDefault(key, Liveness.Alive);
                _reported[key] = state.Liveness;
                if (state.Liveness == Liveness.Silent && before != Liveness.Silent)
                {
                    events.Add(new WatchdogEvent(
                        WatchdogEventKinds.Silent, state.ServiceId, state.InstanceId, state.Version, state.SilentForSeconds, _watchdog, now));
                }
                else if (before == Liveness.Silent && state.Liveness is Liveness.Alive or Liveness.Starting)
                {
                    events.Add(new WatchdogEvent(
                        WatchdogEventKinds.Recovered, state.ServiceId, state.InstanceId, state.Version, null, _watchdog, now));
                }
            }

            foreach (var gone in _reported.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _reported.Remove(gone);
            }
        }
    }

    private void UnseenTransition(WatchdogState state, DateTimeOffset now, List<WatchdogEvent> events)
    {
        if (!_registry.TryGetService(state.ServiceId, out var service) || service is null)
        {
            return;
        }

        // Unseen is never silent. It only expires into an event once the startup grace has passed.
        if (now - service.RegisteredAt > TimeSpan.FromSeconds(_options.StartupGraceSeconds) && _unseenReported.Add(state.ServiceId))
        {
            events.Add(new WatchdogEvent(
                WatchdogEventKinds.UnseenExpired, state.ServiceId, null, null, (now - service.RegisteredAt).TotalSeconds, _watchdog, now));
        }
    }

    private async ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct)
    {
        foreach (var sink in _sinks)
        {
            try
            {
                await sink.PublishAsync(evt, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // One sink failing never stops the others, and never stops detection.
                Interlocked.Increment(ref _sinkFailures);
            }
        }
    }

    private List<WatchdogState> Evaluate(DateTimeOffset now)
    {
        var states = new List<WatchdogState>();
        foreach (var service in _registry.Services.OrderBy(s => s.Descriptor.ServiceId, StringComparer.Ordinal))
        {
            var instances = service.Instances.OrderBy(i => i.Key, StringComparer.Ordinal).ToList();
            if (instances.Count == 0)
            {
                states.Add(new WatchdogState(service.Descriptor.ServiceId, string.Empty, Liveness.Unseen, null, string.Empty, 0, service.TimeoutSeconds));
                continue;
            }

            states.AddRange(instances.Select(i => Evaluate(service, i.Key, i.Value.Snapshot(), now)));
        }

        return states;
    }

    private static WatchdogState Evaluate(ServiceEntry service, string instanceId, InstanceSnapshot s, DateTimeOffset now)
    {
        WatchdogState Make(Liveness liveness, double silentFor) =>
            new(service.Descriptor.ServiceId, instanceId, liveness, s.LastKick, s.Version, silentFor, service.TimeoutSeconds);

        if (s.Suspended)
        {
            return Make(Liveness.Suspended, 0);
        }

        if (s.AwaitingKick)
        {
            return now < s.StartingUntil ? Make(Liveness.Starting, 0) : Make(Liveness.Silent, (now - s.ResumedAt).TotalSeconds);
        }

        if (s.LastKick is not { } last)
        {
            return Make(Liveness.Unseen, 0);
        }

        var silentFor = (now - last).TotalSeconds;
        return silentFor > service.TimeoutSeconds ? Make(Liveness.Silent, silentFor) : Make(Liveness.Alive, silentFor);
    }
}
