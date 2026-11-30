using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The public-facing hysteresis of one component (doc 77 section 8.2). A raw state must hold for the damping time before the public
/// state rises, and the public state falls only after the recovery time of improvement. Pure: time is passed in.
/// </summary>
public sealed class DampedComponentState
{
    private DateTimeOffset? _degradedSince;
    private DateTimeOffset? _outageSince;
    private DateTimeOffset? _belowOutageSince;
    private DateTimeOffset? _greenSince;

    /// <summary>The state the page shows. Starts operational.</summary>
    public ComponentState Public { get; private set; } = ComponentState.Operational;

    /// <summary>Feeds one raw observation (operational, degraded or outage) and returns the public state.</summary>
    public ComponentState Tick(ComponentState raw, DateTimeOffset now, TimeSpan dampDegraded, TimeSpan dampOutage, TimeSpan recover)
    {
        var degraded = raw is ComponentState.Degraded or ComponentState.Outage;
        var outage = raw == ComponentState.Outage;
        _degradedSince = degraded ? _degradedSince ?? now : null;
        _outageSince = outage ? _outageSince ?? now : null;
        _belowOutageSince = outage ? null : _belowOutageSince ?? now;
        _greenSince = raw == ComponentState.Operational ? _greenSince ?? now : null;

        var up = ComponentState.Operational;
        if (_outageSince is { } o && now - o >= dampOutage)
        {
            up = ComponentState.Outage;
        }
        else if (_degradedSince is { } d && now - d >= dampDegraded)
        {
            up = ComponentState.Degraded;
        }

        if (Rank(up) > Rank(Public))
        {
            Public = up;
            return Public;
        }

        if (Public == ComponentState.Outage && _belowOutageSince is { } b && now - b >= recover)
        {
            Public = ComponentState.Degraded;
        }

        if (Public != ComponentState.Operational && _greenSince is { } g && now - g >= recover)
        {
            Public = ComponentState.Operational;
        }

        return Public;
    }

    /// <summary>Severity order for worst-of: operational, degraded, outage.</summary>
    public static int Rank(ComponentState state) => state switch
    {
        ComponentState.Operational => 0,
        ComponentState.Degraded => 1,
        ComponentState.Outage => 2,
        _ => 0,
    };
}
