namespace Bazaar.Contracts.Monitor;

/// <summary>
/// The watchdog read routes (docs/design/75 section 5.2, <c>/api/watchdog/v1</c>). Read-only: nothing here mutates, and the watchdog
/// never acts. Paths are rooted.
/// </summary>
public static class WatchdogRoutes
{
    /// <summary>The route root.</summary>
    public const string Root = "/api/watchdog/v1";

    /// <summary><c>GET</c>: every instance's liveness (<see cref="WatchdogStateDto"/>).</summary>
    public const string State = Root + "/state";

    /// <summary><c>GET</c>: service id to its distinct versions (<see cref="WatchdogVersionsDto"/>).</summary>
    public const string Versions = Root + "/versions";

    /// <summary><c>GET</c>: the boot report. Answers 503 <see cref="MonitorErrors.Unavailable"/> until the boot report source exists (doc 75 section 5.1).</summary>
    public const string Boot = Root + "/boot";
}

/// <summary>One watched instance. <see cref="Liveness"/> is alive, silent, unseen, starting or suspended.</summary>
public sealed record WatchdogRowDto(
    string ServiceId,
    string InstanceId,
    string Liveness,
    DateTimeOffset? LastKickAt,
    string Version,
    double SilentForSeconds,
    int TimeoutSeconds,
    bool Critical);

/// <summary>Every watched instance at one moment.</summary>
public sealed record WatchdogStateDto(IReadOnlyList<WatchdogRowDto> Rows, DateTimeOffset CheckedAt);

/// <summary>Service id to its distinct versions. More than one is normal during a hot swap.</summary>
public sealed record WatchdogVersionsDto(IReadOnlyDictionary<string, IReadOnlyList<string>> Versions);

/// <summary>The sleep-wake routes (docs/design/75 section 5.3, <c>/api/sleepwake/v1</c>). Paths are rooted.</summary>
public static class SleepWakeRoutes
{
    /// <summary>The route root.</summary>
    public const string Root = "/api/sleepwake/v1";

    /// <summary><c>GET</c>: every service's sleep status (<see cref="SleepSnapshotDto"/>).</summary>
    public const string State = Root + "/state";

    /// <summary><c>POST</c> template: wake a service by hand, body <see cref="SleepActionRequestDto"/>.</summary>
    public const string ForceWakeTemplate = Root + "/services/{serviceId}/force-wake";

    /// <summary><c>POST</c> template: sleep a service now, body <see cref="SleepActionRequestDto"/>.</summary>
    public const string SleepNowTemplate = Root + "/services/{serviceId}/sleep-now";

    /// <summary>The force-wake path of one service.</summary>
    public static string ForceWake(string serviceId) => $"{Root}/services/{Uri.EscapeDataString(serviceId)}/force-wake";

    /// <summary>The sleep-now path of one service.</summary>
    public static string SleepNow(string serviceId) => $"{Root}/services/{Uri.EscapeDataString(serviceId)}/sleep-now";
}

/// <summary>One service's sleep status. Policy is never, idle_timeout or scheduled_only; State is running, draining, sleeping, waking, failed or never_sleeps.</summary>
public sealed record SleepRowDto(
    string ServiceId,
    string Policy,
    string State,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? NextWakeAt,
    int WakesLastHour,
    string? Reason);

/// <summary>The rows, whether the viewer may force a wake or a sleep, and when they were read.</summary>
public sealed record SleepSnapshotDto(IReadOnlyList<SleepRowDto> Rows, bool CanForce, DateTimeOffset ReadAt);

/// <summary>The body of a force-wake or sleep-now call. <see cref="Reason"/> is required and is written to the audit entry.</summary>
public sealed record SleepActionRequestDto(string Reason);

/// <summary>The reply to a force-wake or sleep-now call. <see cref="Outcome"/> is a <see cref="MonitorOutcomes"/> name.</summary>
public sealed record SleepActionReplyDto(string Outcome, string? Reason = null);

/// <summary>The outcome names of a sleep-wake action.</summary>
public static class MonitorOutcomes
{
    /// <summary>It worked.</summary>
    public const string Ok = "ok";

    /// <summary>The caller lacks the role.</summary>
    public const string Denied = "denied";

    /// <summary>A rule refused it (policy never, a guard veto, unknown service, missing reason).</summary>
    public const string Refused = "refused";

    /// <summary>The wake or stop failed.</summary>
    public const string Failed = "failed";

    /// <summary>The module is not available.</summary>
    public const string Unavailable = "unavailable";
}

/// <summary>The body of a read error.</summary>
public sealed record MonitorErrorDto(string Error);

/// <summary>Stable error codes of the read routes.</summary>
public static class MonitorErrors
{
    /// <summary>The module, or a source it needs, is not available.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The caller may not read this.</summary>
    public const string Denied = "denied";
}
