using System.Collections.Concurrent;

namespace Bazaar.Server.ToolHooks;

/// <summary>Counts for the Kodo health report (doc 80 section 6.4a): hooks per tier and denials by hook. Thread-safe and lock-free on the hot path.</summary>
public sealed class ToolHookMetrics
{
    private readonly ConcurrentDictionary<string, long[]> _byHook = new(StringComparer.Ordinal);

    /// <summary>Records one non-allow verdict (or fault) of a hook.</summary>
    public void Record(string hookId, HookVerdict verdict)
    {
        var counters = _byHook.GetOrAdd(hookId, static _ => new long[Enum.GetValues<HookVerdict>().Length]);
        Interlocked.Increment(ref counters[(int)verdict]);
    }

    private long _faults;
    private long _lastFaultTick = long.MinValue;

    /// <summary>Records a hook fault: it threw, timed out, returned null or returned an undefined verdict. The call was denied.</summary>
    public void RecordFault(string hookId)
    {
        Record(hookId, HookVerdict.Deny);
        Interlocked.Increment(ref _faults);
        Interlocked.Exchange(ref _lastFaultTick, Environment.TickCount64);
    }

    /// <summary>Faults since start.</summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>True when a hook faulted within the last <paramref name="window"/>.</summary>
    public bool FaultedWithin(TimeSpan window)
    {
        var last = Interlocked.Read(ref _lastFaultTick);
        return last != long.MinValue && Environment.TickCount64 - last < window.TotalMilliseconds;
    }

    /// <summary>How many times a hook gave a verdict.</summary>
    public long Count(string hookId, HookVerdict verdict) =>
        _byHook.TryGetValue(hookId, out var counters) ? Interlocked.Read(ref counters[(int)verdict]) : 0;

    /// <summary>Total denials across every hook.</summary>
    public long TotalDenials => _byHook.Values.Sum(c => Interlocked.Read(ref c[(int)HookVerdict.Deny]));

    /// <summary>The hook ids with at least one record.</summary>
    public IReadOnlyCollection<string> HookIds => _byHook.Keys.ToArray();
}
