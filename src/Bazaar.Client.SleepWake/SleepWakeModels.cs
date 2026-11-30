namespace Bazaar.Client.SleepWake;

/// <summary>When a service may sleep (docs/design/75 section 5.3).</summary>
public enum SleepPolicyKind
{
    Never,
    IdleTimeout,
    ScheduledOnly,
}

/// <summary>Where a service is in its sleep cycle (doc 75 section 5.3).</summary>
public enum SleepStateKind
{
    Running,
    Draining,
    Sleeping,
    Waking,
    Failed,
    NeverSleeps,
}

/// <summary>The words for each state and policy, so colour is never the only carrier.</summary>
public static class SleepWords
{
    public static string State(SleepStateKind state) => state switch
    {
        SleepStateKind.Running => "Running",
        SleepStateKind.Draining => "Draining",
        SleepStateKind.Sleeping => "Asleep",
        SleepStateKind.Waking => "Waking",
        SleepStateKind.Failed => "Failed to wake",
        _ => "Never sleeps",
    };

    public static string Meaning(SleepStateKind state) => state switch
    {
        SleepStateKind.Running => "It is up and can be put to sleep.",
        SleepStateKind.Draining => "It is finishing work before it sleeps.",
        SleepStateKind.Sleeping => "It is stopped on purpose and wakes on the next request.",
        SleepStateKind.Waking => "It is starting and has not answered yet.",
        SleepStateKind.Failed => "The last wake did not complete.",
        _ => "It is always on and cannot be put to sleep.",
    };

    public static string Policy(SleepPolicyKind policy) => policy switch
    {
        SleepPolicyKind.Never => "Never sleeps",
        SleepPolicyKind.IdleTimeout => "Sleeps when idle",
        _ => "Wakes on schedule only",
    };
}

/// <summary>One service's sleep status (doc 75 <c>SleepStatus</c>).</summary>
public sealed record SleepRow(
    string ServiceId,
    SleepPolicyKind Policy,
    SleepStateKind State,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? NextWakeAt,
    int WakesLastHour,
    string? Reason = null)
{
    /// <summary>Force wake applies to a service that is asleep or failed to wake.</summary>
    public bool CanForceWake => State is SleepStateKind.Sleeping or SleepStateKind.Failed;

    /// <summary>Sleep now applies to a running service whose policy is not <see cref="SleepPolicyKind.Never"/>; the module refuses it otherwise.</summary>
    public bool CanSleepNow => State == SleepStateKind.Running && Policy != SleepPolicyKind.Never;
}

/// <summary>One reading: the rows, whether the viewer may force a wake or a sleep, and when it was read.</summary>
public sealed record SleepSnapshot(IReadOnlyList<SleepRow> Rows, bool CanForce, DateTimeOffset ReadAt);

/// <summary>What a read or an action came to.</summary>
public enum SleepOutcome
{
    Ok,
    Denied,
    ModuleAbsent,

    /// <summary>A rule refused it: the policy is never, or a guard vetoed the sleep. The reason is on the result.</summary>
    Refused,
    Failed,
    Unavailable,
}

/// <summary>The result of a read.</summary>
public sealed record SleepRead(SleepOutcome Outcome, SleepSnapshot? Snapshot = null);

/// <summary>The result of a force-wake or sleep-now. <paramref name="Reason"/> is the guard's veto, when there is one.</summary>
public sealed record SleepActionResult(SleepOutcome Outcome, string? Reason = null);

/// <summary>
/// The client's seam to the sleep-wake read and action routes (docs/design/75 section 5.3). They are not built on the server yet, so a head
/// supplies an implementation through <c>PaneModuleContext.With</c>; without one the sub-view says it is not connected. Both actions are
/// audited on the server with the viewer as actor and the reason given; the role that may use them is the server's decision.
/// </summary>
public interface ISleepWakeFeed
{
    ValueTask<SleepRead> ReadAsync(CancellationToken cancellationToken);

    ValueTask<SleepActionResult> ForceWakeAsync(string serviceId, string reason, CancellationToken cancellationToken);

    ValueTask<SleepActionResult> SleepNowAsync(string serviceId, string reason, CancellationToken cancellationToken);
}
