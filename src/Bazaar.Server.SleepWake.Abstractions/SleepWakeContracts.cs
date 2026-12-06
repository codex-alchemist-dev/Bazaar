using Bazaar.Server.Providers;
using Cdax.Core;

namespace Bazaar.Server.SleepWake;

/// <summary>What an operator may choose for a service (doc 75 section 5.3).</summary>
public enum SleepPolicy
{
    /// <summary>Never sleeps. The default for any service that does not declare otherwise.</summary>
    Never,

    /// <summary>Sleeps after its idle timeout with no activity and no veto. Wakes on request.</summary>
    IdleTimeout,

    /// <summary>Sleeps after its idle timeout and wakes only on a schedule or by hand.</summary>
    ScheduledOnly,
}

/// <summary>Where a service is in its sleep life (doc 75 section 5.3).</summary>
public enum SleepState
{
    /// <summary>Awake and serving.</summary>
    Running,

    /// <summary>Refusing new work, waiting for in-flight work up to the drain timeout.</summary>
    Draining,

    /// <summary>Stopped on purpose.</summary>
    Sleeping,

    /// <summary>Starting, waiting for readiness.</summary>
    Waking,

    /// <summary>A wake or a stop failed. A real unhealthy state.</summary>
    Failed,

    /// <summary>Fixed: the profile allows nothing, the service is on the floor list, or no activation path exists.</summary>
    NeverSleeps,
}

/// <summary>Why a service was woken.</summary>
public enum WakeReason
{
    /// <summary>A caller wanted the service.</summary>
    Request,

    /// <summary>A schedule row came due.</summary>
    Schedule,

    /// <summary>A dependent service is waking.</summary>
    Dependency,

    /// <summary>An event named the service.</summary>
    Event,

    /// <summary>A person or a runbook asked.</summary>
    Manual,

    /// <summary>The scheduled full self-test (doc 75 section 5.6).</summary>
    SelfTest,
}

/// <summary>How a wake can be triggered while the service is not running (doc 75 section 5.4).</summary>
public enum ActivationMode
{
    /// <summary>No provider: callers use <see cref="ISleepCoordinator.EnsureAwakeAsync"/> themselves.</summary>
    None,

    /// <summary>A managed loopback relay.</summary>
    Relay,

    /// <summary>A systemd socket unit.</summary>
    SocketUnit,
}

/// <summary>Kinds of real use. Probes and health checks never report any (doc 75 section 5.6).</summary>
public enum ActivityKind
{
    /// <summary>A request or connection.</summary>
    Request,

    /// <summary>A lease is held.</summary>
    Lease,

    /// <summary>Work is in flight.</summary>
    InFlight,
}

/// <summary>A module declares what it can do. An operator can only choose among what the module allows.</summary>
/// <param name="ServiceId">The sleepable service id.</param>
/// <param name="ModuleId">The owning module id.</param>
/// <param name="Allowed">The policies the module allows. Empty means never sleepable.</param>
/// <param name="DefaultPolicy">The shipped default. <see cref="SleepPolicy.Never"/> unless the module says otherwise.</param>
/// <param name="DefaultIdleTimeout">Idle timeout, 30 minutes by default (Resibo <c>idle_timeout_minutes: 30</c>).</param>
/// <param name="DrainTimeout">How long to wait for in-flight work before stopping.</param>
/// <param name="Activation">Activation modes in preference order.</param>
public sealed record SleepProfile(
    string ServiceId,
    string ModuleId,
    IReadOnlySet<SleepPolicy> Allowed,
    SleepPolicy DefaultPolicy,
    TimeSpan DefaultIdleTimeout,
    TimeSpan DrainTimeout,
    IReadOnlyList<ActivationMode> Activation);

/// <summary>Registers sleep profiles.</summary>
public interface ISleepRegistry
{
    /// <summary>Registers (or replaces) a profile. A service with no profile is <see cref="SleepState.NeverSleeps"/>.</summary>
    void Register(SleepProfile profile);
}

/// <summary>Read-only sleep state.</summary>
public interface ISleepStateReader
{
    /// <summary>One service. An unknown service is <see cref="SleepState.NeverSleeps"/> (fail closed).</summary>
    SleepStatus Status(string serviceId);

    /// <summary>Every registered service.</summary>
    IReadOnlyList<SleepStatus> All();
}

/// <summary>The status of one service. <see cref="Reason"/> explains <see cref="SleepState.NeverSleeps"/> and <see cref="SleepState.Failed"/>.</summary>
public sealed record SleepStatus(
    string ServiceId,
    SleepPolicy Policy,
    SleepState State,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? NextWakeAt,
    int WakesLastHour,
    string? Reason = null);

/// <summary>Sleeps and wakes services. Every call carries the actor as a <see cref="Principal"/>.</summary>
public interface ISleepCoordinator
{
    /// <summary>Coalesces concurrent wakes into one start and awaits readiness. Throws <see cref="WakeFailedException"/> on failure or timeout.</summary>
    ValueTask EnsureAwakeAsync(string serviceId, WakeReason reason, Principal by, CancellationToken ct);

    /// <summary>Wakes a service by hand, clearing a failure. Audited.</summary>
    ValueTask ForceWakeAsync(string serviceId, Principal by, string reason, CancellationToken ct);

    /// <summary>Sleeps a service now unless a guard vetoes or its policy forbids. Audited. Throws <see cref="SleepRefusedException"/> when refused.</summary>
    ValueTask SleepNowAsync(string serviceId, Principal by, string reason, CancellationToken ct);
}

/// <summary>A wake failed, timed out, or was refused. The message names the cause and never carries secrets.</summary>
public sealed class WakeFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public WakeFailedException(string serviceId, string message)
        : base(message)
    {
        ServiceId = serviceId;
    }

    /// <summary>Creates the exception with an inner cause.</summary>
    public WakeFailedException(string serviceId, string message, Exception inner)
        : base(message, inner)
    {
        ServiceId = serviceId;
    }

    /// <summary>The service that did not wake.</summary>
    public string ServiceId { get; }
}

/// <summary>A sleep or a policy change was refused. The message names why.</summary>
public sealed class SleepRefusedException(string serviceId, string message) : Exception(message)
{
    /// <summary>The service the request named.</summary>
    public string ServiceId { get; } = serviceId;
}

/// <summary>A module (or a lease holder) vetoes sleep while it has real work.</summary>
public interface ISleepGuard
{
    /// <summary>The service this guard protects.</summary>
    string ServiceId { get; }

    /// <summary>Null means no objection.</summary>
    ValueTask<SleepVeto?> CheckAsync(CancellationToken ct);
}

/// <summary>Why a guard objects.</summary>
public sealed record SleepVeto(string Reason);

/// <summary>Marks real use. Probes and health checks never call this.</summary>
public interface IActivityReporter
{
    /// <summary>Records that <paramref name="serviceId"/> was used just now.</summary>
    void Touch(string serviceId, ActivityKind kind);
}

/// <summary>What the module being slept actually does to stop and start.</summary>
public interface ISleepable
{
    /// <summary>The service this adapter controls.</summary>
    string ServiceId { get; }

    /// <summary>Stops taking new work and finishes in-flight work.</summary>
    ValueTask DrainAsync(CancellationToken ct);

    /// <summary>Stops the service.</summary>
    ValueTask StopAsync(CancellationToken ct);

    /// <summary>Starts the service, optionally at a pinned <paramref name="version"/>.</summary>
    ValueTask StartAsync(string? version, CancellationToken ct);

    /// <summary>True once the service can serve.</summary>
    ValueTask<bool> IsReadyAsync(CancellationToken ct);
}

/// <summary>Provider seam (doc 75 section 5.4). Providers are plain modules; the coordinator receives all of them.</summary>
public interface IActivationProvider
{
    /// <summary>The mode this provider serves.</summary>
    ActivationMode Mode { get; }

    /// <summary>Doc 03 capability reporting: is this provider usable on this machine right now.</summary>
    ValueTask<ProviderStatus> ProbeAsync(CancellationToken ct);

    /// <summary>Starts listening for <paramref name="spec"/>.</summary>
    ValueTask InstallAsync(ActivationSpec spec, CancellationToken ct);

    /// <summary>Stops listening for a service.</summary>
    ValueTask RemoveAsync(string serviceId, CancellationToken ct);
}

/// <summary>Where a service listens for clients, where it really runs, and the host command that wakes it.</summary>
public sealed record ActivationSpec(string ServiceId, string ListenAddress, string TargetAddress, string WakeCommand);

/// <summary>Names the activation endpoints of a service. Null means none is known, so only <see cref="ActivationMode.None"/> is possible.</summary>
public interface IActivationEndpointSource
{
    /// <summary>The spec for <paramref name="serviceId"/>, or null.</summary>
    ActivationSpec? SpecFor(string serviceId);
}

/// <summary>Resolves a service's hard dependencies so waking one wakes the others first (doc 75 section 5.3, dependency wake).</summary>
public interface ISleepDependencySource
{
    /// <summary>Hard dependencies, transitive, dependencies first, in the Core graph's order. Empty when none.</summary>
    IReadOnlyList<string> HardDependenciesOf(string serviceId);
}
