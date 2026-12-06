namespace Bazaar.Server.Skimmer.Promotion;

/// <summary>
/// Tells a full scorer outage from a single failed call (doc 13, "Failure": "During a full outage, <c>skimmer.outage_policy</c> decides
/// whether everything wakes instead"). The scorer is in an outage after N failed calls in a row; one good call ends it. N is
/// <see cref="PromotionSettings.OutageFailureThreshold"/> [PROPOSED, the doc does not define "full outage"]. The count lives in memory:
/// after a restart the scorer must fail again N times before an outage is declared, which is the safe direction (fewer wakes).
/// </summary>
public sealed class ScorerOutageMonitor
{
    private readonly Lock _gate = new();
    private int _consecutiveFailures;

    /// <summary>How many calls in a row have failed.</summary>
    public int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _consecutiveFailures;
            }
        }
    }

    /// <summary>One scorer call timed out, errored, or returned nothing usable.</summary>
    public void RecordFailure()
    {
        lock (_gate)
        {
            if (_consecutiveFailures < int.MaxValue)
            {
                _consecutiveFailures++;
            }
        }
    }

    /// <summary>One scorer call returned a result. It ends any outage.</summary>
    public void RecordSuccess()
    {
        lock (_gate)
        {
            _consecutiveFailures = 0;
        }
    }

    /// <summary>True when at least <paramref name="threshold"/> calls in a row have failed. A threshold below 1 is read as 1.</summary>
    public bool InOutage(int threshold)
    {
        lock (_gate)
        {
            return _consecutiveFailures >= Math.Max(1, threshold);
        }
    }
}
