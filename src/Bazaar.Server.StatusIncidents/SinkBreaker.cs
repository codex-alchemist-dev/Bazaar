namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// One sink's circuit breaker (doc 77 section 7.3, the shape of doc 46 section 7.4): closed, open after five consecutive failures,
/// half-open after 60 seconds (one trial publish). A failing sink never blocks the others, nor incident authoring.
/// </summary>
public sealed class SinkBreaker(TimeProvider clock, int threshold = 5, int reopenSeconds = 60)
{
    private readonly object _gate = new();
    private int _failures;
    private DateTimeOffset? _openedAt;
    private bool _trialInFlight;

    public int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _failures;
            }
        }
    }

    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _openedAt is not null;
            }
        }
    }

    /// <summary>True when a publish may be tried now. When open, one trial is allowed after the reopen delay.</summary>
    public bool TryAcquire()
    {
        lock (_gate)
        {
            if (_openedAt is null)
            {
                return true;
            }

            if (_trialInFlight || clock.GetUtcNow() - _openedAt.Value < TimeSpan.FromSeconds(reopenSeconds))
            {
                return false;
            }

            _trialInFlight = true;
            return true;
        }
    }

    public void RecordSuccess()
    {
        lock (_gate)
        {
            _failures = 0;
            _openedAt = null;
            _trialInFlight = false;
        }
    }

    public void RecordFailure()
    {
        lock (_gate)
        {
            _failures++;
            if (_trialInFlight || _failures >= threshold)
            {
                _openedAt = clock.GetUtcNow();
            }

            _trialInFlight = false;
        }
    }
}
