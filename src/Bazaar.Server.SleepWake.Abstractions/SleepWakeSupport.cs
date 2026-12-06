using Cdax.Core;

namespace Bazaar.Server.SleepWake;

/// <summary>Names, defaults and the never-sleep floor of the module (doc 75 sections 5.3 and 5.11). Pure constants.</summary>
public static class SleepWakeSettingNames
{
    /// <summary>The component id, also the migration namespace with <c>-</c> as <c>_</c>.</summary>
    public const string ModuleId = "sleep-wake";

    /// <summary>The configuration section the module binds.</summary>
    public const string SectionName = "Bazaar:SleepWake";

    /// <summary>Off until the operator opts in, so an install behaves exactly as before.</summary>
    public const string Enabled = "sleepwake.enabled";

    /// <summary>Seconds a draining service has for in-flight work.</summary>
    public const string DrainTimeoutSeconds = "sleepwake.drain_timeout_seconds";

    /// <summary>Seconds a wake has to become ready.</summary>
    public const string WakeTimeoutSeconds = "sleepwake.wake_timeout_seconds";

    /// <summary>Automatic wake retries after a failure.</summary>
    public const string WakeRetryMax = "sleepwake.wake_retry_max";

    /// <summary>Wakes in an hour before a service is pinned awake. Loosening it needs the owner.</summary>
    public const string MaxWakesPerHour = "sleepwake.max_wakes_per_hour";

    /// <summary>Seconds between the idle and schedule checks.</summary>
    public const string ScheduleTickSeconds = "sleepwake.schedule_tick_seconds";

    /// <summary>Shipped default idle timeout: 30 minutes (Resibo deep-dive 38).</summary>
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(30);

    /// <summary>Shipped default for <see cref="DrainTimeoutSeconds"/>.</summary>
    public const int DefaultDrainTimeoutSeconds = 30;

    /// <summary>Shipped default for <see cref="WakeTimeoutSeconds"/>.</summary>
    public const int DefaultWakeTimeoutSeconds = 30;

    /// <summary>Shipped default for <see cref="WakeRetryMax"/>.</summary>
    public const int DefaultWakeRetryMax = 2;

    /// <summary>Shipped default for <see cref="MaxWakesPerHour"/>.</summary>
    public const int DefaultMaxWakesPerHour = 12;

    /// <summary>Shipped default for <see cref="ScheduleTickSeconds"/>.</summary>
    public const int DefaultScheduleTickSeconds = 30;

    /// <summary>The principal the module acts as when no one else did.</summary>
    public static Principal Actor { get; } = Principal.Service(ModuleId);
}

/// <summary>
/// These never sleep (doc 75 section 5.3). A floor, not a setting: no profile and no operator setting can change it. Resibo's list is
/// Auth, Gateway, Health, Persistence, Logs and Watchdog; these are the Bazaar equivalents.
/// </summary>
public static class SleepFloor
{
    /// <summary>Service ids that are never sleepable.</summary>
    public static IReadOnlySet<string> NeverSleep { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "watchdog",
        "sleep-wake",
        "kodo",
        "kodo-sentinel",
        "identity",
        "audit",
        "gc-log-writer",
        "managed-database",
        "cache-presence",
    };

    /// <summary>True when <paramref name="serviceId"/> is on the floor list.</summary>
    public static bool Contains(string serviceId) => NeverSleep.Contains(serviceId);
}

/// <summary>The kinds of schedule v1 supports. Cron is not in v1 (a cron parser would be a new dependency, doc 75 Q5).</summary>
public enum SleepScheduleKind
{
    /// <summary>Every day at <c>HH:mm</c>, optionally followed by a time zone id (<c>03:30 Europe/Berlin</c>; UTC when absent).</summary>
    DailyAt,

    /// <summary>Every ISO-8601 duration, for example <c>PT6H</c>. Not shorter than one minute.</summary>
    Interval,

    /// <summary>Once at an ISO-8601 instant.</summary>
    Once,
}

/// <summary>One wake schedule row (doc 75 section 5.10, <c>sleep_schedule</c>).</summary>
public sealed record SleepScheduleEntry(
    long Id,
    string ServiceId,
    SleepScheduleKind Kind,
    string Spec,
    DateTimeOffset NextWakeAt,
    bool Enabled,
    Principal CreatedBy);

/// <summary>Stores schedule rows. The in-memory store ships; a Postgres store over <c>sleep_schedule</c> follows.</summary>
public interface ISleepScheduleStore
{
    /// <summary>Adds a row and returns it with its id.</summary>
    ValueTask<SleepScheduleEntry> AddAsync(SleepScheduleEntry entry, CancellationToken ct);

    /// <summary>Replaces a row (the next wake, or enabled).</summary>
    ValueTask UpdateAsync(SleepScheduleEntry entry, CancellationToken ct);

    /// <summary>Removes a row.</summary>
    ValueTask RemoveAsync(long id, CancellationToken ct);

    /// <summary>Every row.</summary>
    ValueTask<IReadOnlyList<SleepScheduleEntry>> ListAsync(CancellationToken ct);
}

/// <summary>One state change, kept for history and time travel (doc 75 section 5.10, <c>sleep_transition</c>).</summary>
public sealed record SleepTransition(
    DateTimeOffset At,
    string ServiceId,
    string? Version,
    SleepState From,
    SleepState To,
    string Trigger,
    Principal Actor,
    int? DurationMs);

/// <summary>Stores transitions. Live state is in memory only; transitions are the only thing persisted.</summary>
public interface ISleepTransitionStore
{
    /// <summary>Appends one transition.</summary>
    ValueTask AppendAsync(SleepTransition transition, CancellationToken ct);

    /// <summary>The most recent transitions of a service, newest first.</summary>
    ValueTask<IReadOnlyList<SleepTransition>> RecentAsync(string serviceId, int count, CancellationToken ct);
}

/// <summary>An operator policy change (doc 75 section 5.11, <c>sleepwake.policy.&lt;service&gt;</c>).</summary>
public enum SetPolicyResult
{
    /// <summary>Applied and audited.</summary>
    Applied,

    /// <summary>The service is on the never-sleep floor.</summary>
    RejectedFloor,

    /// <summary>The module did not declare that policy.</summary>
    RejectedNotAllowed,

    /// <summary>The service has no profile, so it cannot sleep at all.</summary>
    RejectedNoProfile,
}

/// <summary>Changes policy and schedules. Every change is audited with the changer's principal.</summary>
public interface ISleepPolicyAdmin
{
    /// <summary>Moves a service to a policy its module allows. Never enables sleep on a module that did not declare it.</summary>
    ValueTask<SetPolicyResult> SetPolicyAsync(string serviceId, SleepPolicy policy, Principal by, CancellationToken ct);

    /// <summary>Adds a wake schedule. Throws <see cref="ArgumentException"/> for a spec that does not parse or a service that cannot sleep.</summary>
    ValueTask<SleepScheduleEntry> AddScheduleAsync(string serviceId, SleepScheduleKind kind, string spec, Principal by, CancellationToken ct);

    /// <summary>Removes a schedule row.</summary>
    ValueTask RemoveScheduleAsync(long id, Principal by, CancellationToken ct);
}

/// <summary>One sleep/wake event. <see cref="Actor"/> is a <see cref="Principal"/> (doc 75 section 5.12).</summary>
public sealed record SleepWakeEvent(
    string Kind,
    string ServiceId,
    string? Version,
    string Trigger,
    Principal Actor,
    DateTimeOffset At,
    string? Reason = null,
    int? DurationMs = null);

/// <summary>Event kinds; each maps to the audit kind <c>sleepwake.&lt;kind&gt;</c> with <c>_</c> as <c>.</c> where doc 75 section 5.12 says so.</summary>
public static class SleepWakeEventKinds
{
    /// <summary><c>sleepwake.slept</c>.</summary>
    public const string Slept = "slept";

    /// <summary><c>sleepwake.woke</c>.</summary>
    public const string Woke = "woke";

    /// <summary><c>sleepwake.wake_failed</c>.</summary>
    public const string WakeFailed = "wake_failed";

    /// <summary><c>sleepwake.force_wake</c>.</summary>
    public const string ForceWake = "force_wake";

    /// <summary><c>sleepwake.pinned_awake</c>.</summary>
    public const string PinnedAwake = "pinned_awake";

    /// <summary><c>sleepwake.policy.changed</c>, for a policy or a schedule change.</summary>
    public const string PolicyChanged = "policy_changed";

    /// <summary><c>sleepwake.action.denied</c>: a force-wake or sleep-now attempt the permission gate refused. The event's trigger is the action, its reason a fixed denial code, never the caller's text.</summary>
    public const string ActionDenied = "action_denied";

    /// <summary>A stop that failed or hung. Not named in doc 75 section 5.12; see the report's questions.</summary>
    public const string StopFailed = "stop_failed";
}

/// <summary>Receives sleep/wake events (audit, Kodo observation, push alert). A sink that throws never stops the others.</summary>
public interface ISleepWakeEventSink
{
    /// <summary>Publishes one event.</summary>
    ValueTask PublishAsync(SleepWakeEvent evt, CancellationToken ct);
}
