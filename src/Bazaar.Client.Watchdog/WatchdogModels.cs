namespace Bazaar.Client.Watchdog;

/// <summary>Liveness of one watched instance (docs/design/75 section 5.2). <c>Unseen</c> is never <c>Silent</c>: a service that has not started is not one that stopped.</summary>
public enum LivenessKind
{
    Alive,
    Silent,
    Unseen,
    Starting,
    Suspended,
}

/// <summary>The words for each liveness, so colour is never the only carrier.</summary>
public static class WatchdogWords
{
    public static string Word(LivenessKind liveness) => liveness switch
    {
        LivenessKind.Alive => "Alive",
        LivenessKind.Silent => "Silent",
        LivenessKind.Unseen => "Not seen yet",
        LivenessKind.Starting => "Starting",
        _ => "Suspended",
    };

    /// <summary>What the state means, in one plain sentence.</summary>
    public static string Meaning(LivenessKind liveness) => liveness switch
    {
        LivenessKind.Alive => "It is sending heartbeats.",
        LivenessKind.Silent => "It has stopped sending heartbeats.",
        LivenessKind.Unseen => "It has not started yet, which is not the same as stopped.",
        LivenessKind.Starting => "It is new or just woke and has not sent its first heartbeat.",
        _ => "It was stopped on purpose, so silence is expected.",
    };

    /// <summary>Sort rank: the states that need a person first.</summary>
    public static int Rank(LivenessKind liveness) => liveness switch
    {
        LivenessKind.Silent => 0,
        LivenessKind.Starting => 1,
        LivenessKind.Unseen => 2,
        LivenessKind.Suspended => 3,
        _ => 4,
    };
}

/// <summary>One watched instance. The key is the service and the instance, so a healthy new instance never vouches for a hung old one.</summary>
public sealed record WatchdogRow(
    string ServiceId,
    string InstanceId,
    LivenessKind Liveness,
    DateTimeOffset? LastKickAt,
    string Version,
    double SilentForSeconds,
    int TimeoutSeconds,
    bool Critical);

/// <summary>One reading of the watchdog: the rows, the versions per service, and when the detector last checked.</summary>
public sealed record WatchdogSnapshot(IReadOnlyList<WatchdogRow> Rows, IReadOnlyDictionary<string, IReadOnlyList<string>> FleetVersions, DateTimeOffset CheckedAt);

/// <summary>What a read came to.</summary>
public enum WatchdogOutcome
{
    Ok,
    Denied,

    /// <summary>The server has no watchdog module (or no read route).</summary>
    ModuleAbsent,
    Unavailable,
}

/// <summary>The result of one read.</summary>
public sealed record WatchdogRead(WatchdogOutcome Outcome, WatchdogSnapshot? Snapshot = null);

/// <summary>
/// The client's seam to the watchdog read API (docs/design/75 section 5.2, <c>GET /api/watchdog/v1/state</c> and <c>/versions</c>). The route
/// is not built on the server yet, so a head supplies an implementation through <c>PaneModuleContext.With</c>; without one the sub-view says
/// it is not connected. The view is read-only: the watchdog detects and never acts.
/// </summary>
public interface IWatchdogFeed
{
    ValueTask<WatchdogRead> ReadAsync(CancellationToken cancellationToken);
}
