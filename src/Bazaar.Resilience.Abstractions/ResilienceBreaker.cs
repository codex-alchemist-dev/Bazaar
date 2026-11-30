using Bazaar.Resilience;

namespace Bazaar.Resilience;

/// <summary>One upstream's circuit breaker: a sliding window of outcomes, open, half-open with a single probe.</summary>
internal sealed class ResilienceBreaker
{
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Queue<(long Ticks, bool Ok)> _window = new();
    private BreakerState _state = BreakerState.Closed;
    private DateTimeOffset _openUntil;
    private bool _probeInFlight;

    public ResilienceBreaker(TimeProvider time) => _time = time;

    private enum BreakerState
    {
        Closed,
        Open,
        HalfOpen,
    }

    public string State
    {
        get
        {
            lock (_gate)
            {
                return _state.ToString();
            }
        }
    }

    public DateTimeOffset? OpenUntil
    {
        get
        {
            lock (_gate)
            {
                return _state == BreakerState.Open ? _openUntil : null;
            }
        }
    }

    /// <summary>Asks to make a call. <paramref name="probe"/> is true when this call is the half-open probe.</summary>
    public bool TryAcquire(HttpResilienceProfile profile, out bool probe)
    {
        probe = false;
        if (profile.BreakerBreakDuration <= TimeSpan.Zero)
        {
            return true;
        }

        lock (_gate)
        {
            switch (_state)
            {
                case BreakerState.Closed:
                    return true;
                case BreakerState.Open:
                    if (_time.GetUtcNow() < _openUntil)
                    {
                        return false;
                    }

                    _state = BreakerState.HalfOpen;
                    _probeInFlight = true;
                    probe = true;
                    return true;
                default:
                    if (_probeInFlight)
                    {
                        return false;
                    }

                    _probeInFlight = true;
                    probe = true;
                    return true;
            }
        }
    }

    /// <summary>Reports the outcome of a call that <see cref="TryAcquire"/> admitted.</summary>
    /// <returns>The new state name when it changed, otherwise null.</returns>
    public string? Record(HttpResilienceProfile profile, bool ok, bool probe)
    {
        if (profile.BreakerBreakDuration <= TimeSpan.Zero)
        {
            return null;
        }

        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (probe)
            {
                _probeInFlight = false;
                if (ok)
                {
                    _state = BreakerState.Closed;
                    _window.Clear();
                    return "Closed";
                }

                _state = BreakerState.Open;
                _openUntil = now + profile.BreakerBreakDuration;
                return "Open";
            }

            if (_state != BreakerState.Closed)
            {
                return null; // A straggler from before the break. The probe decides.
            }

            var ticks = _time.GetTimestamp();
            _window.Enqueue((ticks, ok));
            var cutoff = ticks - (long)(profile.BreakerSamplingDuration.TotalSeconds * _time.TimestampFrequency);
            while (_window.Count > 0 && _window.Peek().Ticks < cutoff)
            {
                _window.Dequeue();
            }

            if (_window.Count < profile.BreakerMinimumThroughput)
            {
                return null;
            }

            var failed = _window.Count(w => !w.Ok);
            if ((double)failed / _window.Count < profile.BreakerFailureRatio)
            {
                return null;
            }

            _state = BreakerState.Open;
            _openUntil = now + profile.BreakerBreakDuration;
            _window.Clear();
            return "Open";
        }
    }
}
