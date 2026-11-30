using System.Collections.Concurrent;
using Bazaar.Resilience;

namespace Bazaar.Resilience;

/// <summary>
/// The state every handler instance shares: one breaker per client and upstream, one concurrency gate per client. Handlers are rebuilt
/// by the client factory every couple of minutes; this state outlives them.
/// </summary>
public sealed class ResilienceRegistry : IHttpResilienceState
{
    private readonly ConcurrentDictionary<(string Client, string Upstream), ResilienceBreaker> _breakers = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly Action<string, string, string>? _onChange;

    /// <param name="time">The clock; tests pass a fake.</param>
    /// <param name="onBreakerChange">Called with client, upstream and the new state when a breaker changes state.</param>
    public ResilienceRegistry(TimeProvider? time = null, Action<string, string, string>? onBreakerChange = null)
    {
        Time = time ?? TimeProvider.System;
        _onChange = onBreakerChange;
    }

    internal TimeProvider Time { get; }

    /// <summary>The jitter source, 0 up to 1. Tests replace it.</summary>
    public Func<double> Random { get; set; } = System.Random.Shared.NextDouble;

    internal ResilienceBreaker Breaker(string client, string upstream) =>
        _breakers.GetOrAdd((client, upstream), _ => new ResilienceBreaker(Time));

    /// <summary>The client's concurrency gate, sized when first used. A changed cap applies after a restart.</summary>
    internal SemaphoreSlim Gate(string client, int max) =>
        _gates.GetOrAdd(client, _ => new SemaphoreSlim(max, max));

    internal void Changed(string client, string upstream, string state) => _onChange?.Invoke(client, upstream, state);

    public IReadOnlyList<HttpBreakerSnapshot> Breakers() =>
        _breakers
            .Select(kv => new HttpBreakerSnapshot(kv.Key.Client, kv.Key.Upstream, kv.Value.State, kv.Value.OpenUntil))
            .OrderBy(s => s.Client, StringComparer.Ordinal)
            .ThenBy(s => s.Upstream, StringComparer.Ordinal)
            .ToList();
}
