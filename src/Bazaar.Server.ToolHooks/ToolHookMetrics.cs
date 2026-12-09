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

    /// <summary>How many times a hook gave a verdict.</summary>
    public long Count(string hookId, HookVerdict verdict) =>
        _byHook.TryGetValue(hookId, out var counters) ? Interlocked.Read(ref counters[(int)verdict]) : 0;

    /// <summary>Total denials across every hook.</summary>
    public long TotalDenials => _byHook.Values.Sum(c => Interlocked.Read(ref c[(int)HookVerdict.Deny]));

    /// <summary>The hook ids with at least one record.</summary>
    public IReadOnlyCollection<string> HookIds => _byHook.Keys.ToArray();
}

/// <summary>A module that needs its hook loaded declares it here. A chain built without the hook refuses to start (doc 80 6.4a rule 5).</summary>
/// <param name="HookId">The hook's <see cref="IPreToolHook.Id"/> or <see cref="IPostToolHook.Id"/>.</param>
/// <param name="Tier">The tier it must run in.</param>
public sealed record HookRequirement(string HookId, HookTier Tier);
