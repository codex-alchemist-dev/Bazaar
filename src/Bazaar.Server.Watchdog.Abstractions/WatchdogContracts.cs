using System.Diagnostics.CodeAnalysis;
using Cdax.Core;

namespace Bazaar.Server.Watchdog;

/// <summary>What the watchdog believes about one instance (doc 75 section 5.2). <c>Silent</c> is never reported for a service that has not started.</summary>
public enum Liveness
{
    /// <summary>The instance kicked within its timeout.</summary>
    Alive,

    /// <summary>The instance kicked before and has gone quiet for longer than its timeout.</summary>
    Silent,

    /// <summary>A registered service that has never kicked. Never silent: a service that has not started is not one that stopped.</summary>
    Unseen,

    /// <summary>A just-resumed instance waiting for its first kick, inside its startup grace.</summary>
    Starting,

    /// <summary>Deliberately stopped (sleep, restart, shutdown). Never reported silent.</summary>
    Suspended,
}

/// <summary>Single (the default) or Multi version instances of one service (doc 75 section 5.9).</summary>
public enum InstanceMode
{
    /// <summary>One instance at a time. A second version is refused, not queued.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "The name is fixed by doc 75 section 5.2.")]
    Single,

    /// <summary>Several versions may run at once; the descriptor carries a written reason.</summary>
    Multi,
}

/// <summary>Declares one watched loop or out-of-process service (doc 75 section 5.2).</summary>
/// <param name="ServiceId">The watched service id, for example <c>turn-runner</c>.</param>
/// <param name="ModuleId">The owning module id.</param>
/// <param name="Mode">Single or Multi.</param>
/// <param name="KickIntervalSeconds">How often the service kicks, or null for the install default.</param>
/// <param name="TimeoutSeconds">Silence timeout, or null for the install default. Never below twice the kick interval.</param>
/// <param name="MultiReason">Why several versions may run. Required for <see cref="InstanceMode.Multi"/>.</param>
/// <param name="Critical">True when silence of this service is critical to Kodo (the <c>watchdog.silent_services</c> probe, doc 75 section 5.6).</param>
public sealed record WatchedServiceDescriptor(
    string ServiceId,
    string ModuleId,
    InstanceMode Mode = InstanceMode.Single,
    int? KickIntervalSeconds = null,
    int? TimeoutSeconds = null,
    string? MultiReason = null,
    bool Critical = false);

/// <summary>One kick. Carries ids and a version only: no host names, no secrets, no content (doc 75 section 8).</summary>
public sealed record Heartbeat(string ServiceId, string InstanceId, string Version, DateTimeOffset KickedAt);

/// <summary>The current view of one instance. <see cref="InstanceId"/> is empty for a registered service no instance has kicked yet.</summary>
public sealed record WatchdogState(
    string ServiceId,
    string InstanceId,
    Liveness Liveness,
    DateTimeOffset? LastKickAt,
    string Version,
    double SilentForSeconds,
    int TimeoutSeconds);

/// <summary>A snapshot of every state at one moment.</summary>
public sealed record SilenceReport(IReadOnlyList<WatchdogState> States, DateTimeOffset CheckedAt)
{
    /// <summary>The distinct ids of services with at least one silent instance.</summary>
    public IEnumerable<string> SilentServices =>
        States.Where(s => s.Liveness == Liveness.Silent).Select(s => s.ServiceId).Distinct(StringComparer.Ordinal);
}

/// <summary>Hot path. No I/O.</summary>
public interface IWatchdogClient
{
    /// <summary>Records that <paramref name="instanceId"/> of <paramref name="serviceId"/> is alive at <paramref name="version"/>. A kick for a service nobody registered is dropped.</summary>
    void Kick(string serviceId, string instanceId, string version);
}

/// <summary>Registration of watched services and retirement of instances.</summary>
public interface IWatchdogRegistry
{
    /// <summary>Registers (or replaces) a descriptor. Throws <see cref="ArgumentException"/> when it breaks the timeout floor or is malformed.</summary>
    void Register(WatchedServiceDescriptor descriptor);

    /// <summary>Drops a retired instance so it does not stay silent forever. Audited.</summary>
    void Retire(string serviceId, string instanceId, Principal by, string reason);
}

/// <summary>Read-only view. Never restarts anything.</summary>
public interface IWatchdogReader
{
    /// <summary>The current view of every registered service and instance.</summary>
    SilenceReport Check();

    /// <summary>One instance. An instance nobody has seen is <see cref="Liveness.Unseen"/>.</summary>
    WatchdogState State(string serviceId, string instanceId);

    /// <summary>Service id to its distinct versions. More than one is normal during a hot swap.</summary>
    IReadOnlyDictionary<string, IReadOnlyList<string>> FleetVersions();
}

/// <summary>Sleep/wake (or anything that deliberately stops a service) calls this so a stopped service is not silent.</summary>
public interface IWatchdogSuspension
{
    /// <summary>Marks the instance suspended.</summary>
    void Suspend(string serviceId, string instanceId, Principal by, string reason);

    /// <summary>Ends suspension; the instance is <see cref="Liveness.Starting"/> until its first kick or <paramref name="startupGrace"/> passes.</summary>
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "The name is fixed by doc 75 section 5.2.")]
    void Resume(string serviceId, string instanceId, TimeSpan startupGrace);
}

/// <summary>Piggyback seam: a lease ledger may extend a TTL on a kick (CONVERGENCE row 4). No ledger is defined here.</summary>
public interface IKickListener
{
    /// <summary>Called on the kicking thread for every accepted kick. Must not block.</summary>
    void OnKick(Heartbeat heartbeat);
}

/// <summary>Silence and recovery events go to every registered sink (Kodo observation, audit, push alert).</summary>
public interface IWatchdogEventSink
{
    /// <summary>Publishes one event. A sink that throws never stops the others.</summary>
    ValueTask PublishAsync(WatchdogEvent evt, CancellationToken ct);
}

/// <summary>One watchdog event. <see cref="Actor"/> is a <see cref="Principal"/> (doc 75 section 5.12).</summary>
public sealed record WatchdogEvent(
    string Kind,
    string ServiceId,
    string? InstanceId,
    string? Version,
    double? SilentForSeconds,
    Principal Actor,
    DateTimeOffset At,
    string? Reason = null);

/// <summary>The event kinds (doc 75 section 5.2) plus <see cref="Registered"/>, which the audit kind <c>watchdog.service.registered</c> needs.</summary>
public static class WatchdogEventKinds
{
    /// <summary>An instance went quiet past its timeout.</summary>
    public const string Silent = "silent";

    /// <summary>A silent instance kicked again.</summary>
    public const string Recovered = "recovered";

    /// <summary>A registered service never kicked within its startup grace.</summary>
    public const string UnseenExpired = "unseen_expired";

    /// <summary>A new version kicked for a known instance id.</summary>
    public const string VersionChanged = "version_changed";

    /// <summary>An instance was retired.</summary>
    public const string Retired = "retired";

    /// <summary>The detector loop itself stalled and has resumed.</summary>
    public const string DetectorStalled = "detector_stalled";

    /// <summary>A descriptor was registered.</summary>
    public const string Registered = "registered";
}

/// <summary>Marks a hosted background loop as watched: it must have a registered <see cref="WatchedServiceDescriptor"/> and kick (doc 75 section 9).</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class WatchedLoopAttribute(string serviceId) : Attribute
{
    /// <summary>The watched service id the loop kicks as.</summary>
    public string ServiceId { get; } = serviceId;
}
