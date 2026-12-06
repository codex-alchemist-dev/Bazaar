namespace Bazaar.Server.IssueFiler;

/// <summary>
/// The sink burst breaker (doc 70 section 6.6): ten failures within five minutes open the sink for fifteen minutes. While open, new
/// filings wait in <c>issue_hold</c> with reason <c>sink_failed</c> instead of hitting the sink. State is in memory, per sink, and starts
/// closed after a restart, which is the safe direction because the first failures re-open it.
/// </summary>
public sealed class SinkBreaker
{
    /// <summary>Failures that open the breaker.</summary>
    public const int Threshold = 10;

    /// <summary>The window the failures are counted in.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>How long the breaker stays open.</summary>
    public static readonly TimeSpan OpenFor = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, State> _sinks = new(StringComparer.Ordinal);

    /// <summary>Creates a breaker on the given clock.</summary>
    public SinkBreaker(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>True while the sink is open, so calls must not be made.</summary>
    public bool IsOpen(string sinkId)
    {
        lock (_gate)
        {
            return _sinks.TryGetValue(sinkId, out var s) && s.OpenUntil > _clock.GetUtcNow();
        }
    }

    /// <summary>Records one failed sink call. Returns true when this failure opened the breaker.</summary>
    public bool RecordFailure(string sinkId)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            if (!_sinks.TryGetValue(sinkId, out var s))
            {
                s = new State();
                _sinks[sinkId] = s;
            }

            s.Failures.RemoveAll(t => now - t > Window);
            s.Failures.Add(now);
            if (s.Failures.Count >= Threshold && s.OpenUntil <= now)
            {
                s.OpenUntil = now + OpenFor;
                s.Failures.Clear();
                return true;
            }

            return false;
        }
    }

    /// <summary>Forgets the sink's failures and closes it (an operator resumed it).</summary>
    public void Reset(string sinkId)
    {
        lock (_gate)
        {
            _sinks.Remove(sinkId);
        }
    }

    private sealed class State
    {
        public List<DateTimeOffset> Failures { get; } = [];

        public DateTimeOffset OpenUntil { get; set; }
    }
}
