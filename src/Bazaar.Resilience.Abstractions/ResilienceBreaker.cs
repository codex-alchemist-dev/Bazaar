using Cdax.Kodo.Probes;

namespace Bazaar.Resilience;

/// <summary>
/// The per-client, per-upstream breaker of the HTTP handler. It is a thin adapter over Kodo's
/// <see cref="CircuitBreaker"/> (doc 85: Kodo owns the breaker) in failure-ratio mode: the break opens when, within the sampling
/// window, at least the minimum throughput ran and the failed share reached the ratio. A <c>BreakerBreakDuration</c> of zero turns
/// the breaker off. Open lasts the break duration, then one half-open probe decides: pass closes it, fail opens it again.
/// </summary>
internal sealed class ResilienceBreaker
{
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private (TimeSpan Break, double Ratio, int Throughput, TimeSpan Sampling) _built;
    private CircuitBreaker? _breaker;
    private BreakerTicket _probeTicket;

    public ResilienceBreaker(TimeProvider time) => _time = time;

    public string State
    {
        get
        {
            lock (_gate)
            {
                return (_breaker?.State ?? BreakerState.Closed).ToString();
            }
        }
    }

    public DateTimeOffset? OpenUntil
    {
        get
        {
            lock (_gate)
            {
                if (_breaker is null)
                {
                    return null;
                }

                var (state, _, changedAt) = _breaker.Snapshot();
                return state == BreakerState.Open ? changedAt + _built.Break : null;
            }
        }
    }

    public bool TryAcquire(HttpResilienceProfile profile, out bool probe)
    {
        probe = false;
        if (profile.BreakerBreakDuration <= TimeSpan.Zero)
        {
            return true;
        }

        lock (_gate)
        {
            var breaker = BreakerFor(profile);
            if (!breaker.TryEnter(out var ticket))
            {
                return false;
            }

            if (ticket.IsTrial)
            {
                _probeTicket = ticket;
                probe = true;
            }

            return true;
        }
    }

    public string? Record(HttpResilienceProfile profile, bool ok, bool probe)
    {
        if (profile.BreakerBreakDuration <= TimeSpan.Zero)
        {
            return null;
        }

        lock (_gate)
        {
            var breaker = BreakerFor(profile);
            if (probe)
            {
                breaker.Record(_probeTicket, failed: !ok);
                return ok ? "Closed" : "Open";
            }

            // A call from before the break is a straggler: the probe decides, so it changes nothing.
            if (breaker.State != BreakerState.Closed || !breaker.TryEnter(out var ticket))
            {
                return null;
            }

            if (ticket.IsTrial)
            {
                breaker.ReleaseTrial(ticket);
                return null;
            }

            breaker.Record(ticket, failed: !ok);
            return breaker.State == BreakerState.Open ? "Open" : null;
        }
    }

    // Built from the first profile seen. A changed profile builds a fresh breaker (closed), so a settings change takes effect.
    private CircuitBreaker BreakerFor(HttpResilienceProfile profile)
    {
        var key = (profile.BreakerBreakDuration, profile.BreakerFailureRatio, profile.BreakerMinimumThroughput, profile.BreakerSamplingDuration);
        if (_breaker is null || key != _built)
        {
            _built = key;
            _breaker = new CircuitBreaker(
                new CircuitBreakerOptions
                {
                    Cooldown = profile.BreakerBreakDuration,
                    RatioWindow = new FailureRatioWindow(profile.BreakerFailureRatio, profile.BreakerMinimumThroughput, profile.BreakerSamplingDuration),
                },
                _time);
        }

        return _breaker;
    }
}
