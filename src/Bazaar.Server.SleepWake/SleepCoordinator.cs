using System.Collections.Concurrent;
using Bazaar.Server.Watchdog;
using Cdax.Core;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// The sleep/wake state machine (doc 75 section 5.3): <c>Running</c>, <c>Draining</c>, <c>Sleeping</c>, <c>Waking</c>,
/// <c>Failed</c> and the fixed <c>NeverSleeps</c>. Fail closed: a service with no profile, an empty allowed set, a floor id, no
/// <see cref="ISleepable"/> or no usable activation path never sleeps. Concurrent wakes share one start. Time comes from the injected
/// <see cref="TimeProvider"/>, so no test waits on wall time.
/// </summary>
public sealed partial class SleepCoordinator : ISleepCoordinator, ISleepRegistry, ISleepStateReader, IActivityReporter
{
    private static readonly TimeSpan _storm = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, ServiceRuntime> _services = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ISleepable> _sleepables;
    private readonly ISleepGuard[] _guards;
    private readonly IActivationProvider[] _providers;
    private readonly ISleepWakeEventSink[] _sinks;
    private readonly IActivationEndpointSource? _endpoints;
    private readonly ISleepDependencySource? _dependencies;
    private readonly ISleepTransitionStore _transitions;
    private readonly IWatchdogSuspension? _suspension;
    private readonly IWatchdogReader? _watchdog;
    private readonly TimeProvider _clock;
    private readonly SleepWakeOptions _options;
    private long _lastTickTicks;
    private long _sinkFailures;

    /// <summary>Creates a coordinator.</summary>
    public SleepCoordinator(
        TimeProvider clock,
        SleepWakeOptions options,
        ISleepTransitionStore transitions,
        IEnumerable<ISleepable>? sleepables = null,
        IEnumerable<ISleepGuard>? guards = null,
        IEnumerable<IActivationProvider>? providers = null,
        IEnumerable<ISleepWakeEventSink>? sinks = null,
        IActivationEndpointSource? endpoints = null,
        ISleepDependencySource? dependencies = null,
        IWatchdogSuspension? suspension = null,
        IWatchdogReader? watchdog = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _transitions = transitions ?? throw new ArgumentNullException(nameof(transitions));
        _sleepables = (sleepables ?? []).ToDictionary(s => s.ServiceId, StringComparer.Ordinal);
        _guards = [.. guards ?? []];
        _providers = [.. providers ?? []];
        _sinks = [.. sinks ?? []];
        _endpoints = endpoints;
        _dependencies = dependencies;
        _suspension = suspension;
        _watchdog = watchdog;
        _lastTickTicks = clock.GetUtcNow().UtcTicks;
    }

    /// <summary>When the last tick finished (or the coordinator was created). Health liveness reads it.</summary>
    public DateTimeOffset LastTickAt => new(Interlocked.Read(ref _lastTickTicks), TimeSpan.Zero);

    /// <summary>Events a sink threw on. Counted, never rethrown.</summary>
    public long SinkFailures => Interlocked.Read(ref _sinkFailures);

    /// <inheritdoc />
    public void Register(SleepProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.ServiceId))
        {
            throw new ArgumentException("A profile needs a service id.", nameof(profile));
        }

        var runtime = new ServiceRuntime(profile, _sleepables.GetValueOrDefault(profile.ServiceId), _clock.GetUtcNow());
        Apply(runtime);
        _services[profile.ServiceId] = runtime;
    }

    /// <summary>Works out the effective policy, idle timeout and fixed state of a runtime. Operator settings can only choose what the module allows.</summary>
    private void Apply(ServiceRuntime rt)
    {
        var profile = rt.Profile;
        rt.Policy = SleepPolicy.Never;
        rt.State = SleepState.NeverSleeps;
        if (SleepFloor.Contains(profile.ServiceId) || SleepFloor.Contains(profile.ModuleId))
        {
            rt.Reason = "never-sleep floor";
            return;
        }

        if (profile.Allowed.Count == 0 || profile.Allowed.All(p => p == SleepPolicy.Never))
        {
            rt.Reason = "the profile allows no sleep";
            return;
        }

        if (rt.Sleepable is null)
        {
            rt.Reason = "no ISleepable adapter is registered";
            return;
        }

        var wanted = _options.Policies.TryGetValue(profile.ServiceId, out var chosen) ? chosen : profile.DefaultPolicy;
        rt.Policy = profile.Allowed.Contains(wanted) ? wanted : SleepPolicy.Never;
        var minutes = _options.IdleTimeoutMinutes.TryGetValue(profile.ServiceId, out var m) ? TimeSpan.FromMinutes(m) : profile.DefaultIdleTimeout;
        rt.IdleTimeout = minutes < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : minutes;
        rt.State = SleepState.Running;
        rt.Reason = null;
    }

    /// <inheritdoc />
    public SleepStatus Status(string serviceId)
    {
        ArgumentNullException.ThrowIfNull(serviceId);
        return _services.TryGetValue(serviceId, out var rt)
            ? Snapshot(rt, _clock.GetUtcNow())
            : new SleepStatus(serviceId, SleepPolicy.Never, SleepState.NeverSleeps, null, null, 0, "no sleep profile is registered");
    }

    /// <inheritdoc />
    public IReadOnlyList<SleepStatus> All()
    {
        var now = _clock.GetUtcNow();
        return [.. _services.Values.OrderBy(r => r.Profile.ServiceId, StringComparer.Ordinal).Select(r => Snapshot(r, now))];
    }

    internal bool IsActivationIntact(string serviceId) => _services.TryGetValue(serviceId, out var rt) && rt.PathIntact;

    internal void SetNextWake(string serviceId, DateTimeOffset? at)
    {
        if (_services.TryGetValue(serviceId, out var rt))
        {
            lock (rt.Gate)
            {
                rt.NextWakeAt = at;
            }
        }
    }

    private static SleepStatus Snapshot(ServiceRuntime rt, DateTimeOffset now)
    {
        lock (rt.Gate)
        {
            return new SleepStatus(
                rt.Profile.ServiceId, rt.Policy, rt.State, rt.LastActivityAt, rt.NextWakeAt, WakesInWindow(rt, now), rt.Reason);
        }
    }

    /// <inheritdoc />
    public void Touch(string serviceId, ActivityKind kind)
    {
        if (_services.TryGetValue(serviceId, out var rt))
        {
            lock (rt.Gate)
            {
                rt.LastActivityAt = _clock.GetUtcNow();
            }
        }
    }

    private static int WakesInWindow(ServiceRuntime rt, DateTimeOffset now)
    {
        while (rt.Wakes.Count > 0 && now - rt.Wakes.Peek() > _storm)
        {
            rt.Wakes.Dequeue();
        }

        return rt.Wakes.Count;
    }

    /// <summary>Applies an operator policy change. The module's allowed set and the floor list are never loosened.</summary>
    internal SetPolicyResult TrySetPolicy(string serviceId, SleepPolicy policy)
    {
        if (SleepFloor.Contains(serviceId))
        {
            return SetPolicyResult.RejectedFloor;
        }

        if (!_services.TryGetValue(serviceId, out var rt) || rt.Sleepable is null)
        {
            return SetPolicyResult.RejectedNoProfile;
        }

        lock (rt.Gate)
        {
            if (rt.State == SleepState.NeverSleeps && !rt.ActivationBlocked)
            {
                return SetPolicyResult.RejectedNoProfile;
            }

            if (policy != SleepPolicy.Never && !rt.Profile.Allowed.Contains(policy))
            {
                return SetPolicyResult.RejectedNotAllowed;
            }

            rt.Policy = policy;
            return SetPolicyResult.Applied;
        }
    }

    private async ValueTask PublishAsync(SleepWakeEvent evt, CancellationToken ct)
    {
        foreach (var sink in _sinks)
        {
            try
            {
                await sink.PublishAsync(evt, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // One sink failing never stops a wake, a sleep or another sink.
                Interlocked.Increment(ref _sinkFailures);
            }
        }
    }

    internal ValueTask PublishPolicyChangedAsync(string serviceId, Principal by, string detail, CancellationToken ct) =>
        PublishAsync(new SleepWakeEvent(SleepWakeEventKinds.PolicyChanged, serviceId, null, "policy", by, _clock.GetUtcNow(), detail), ct);

    private async ValueTask RecordAsync(
        ServiceRuntime rt, SleepState from, SleepState to, string trigger, Principal actor, TimeSpan? duration, CancellationToken ct)
    {
        try
        {
            await _transitions.AppendAsync(
                new SleepTransition(_clock.GetUtcNow(), rt.Profile.ServiceId, null, from, to, trigger, actor, duration is { } d ? (int)d.TotalMilliseconds : null),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _sinkFailures);
        }
    }

    private void SuspendWatchdog(string serviceId, string reason)
    {
        if (_suspension is null || _watchdog is null)
        {
            return;
        }

        foreach (var instance in WatchdogInstances(serviceId))
        {
            _suspension.Suspend(serviceId, instance, SleepWakeSettingNames.Actor, reason);
        }
    }

    private void ResumeWatchdog(string serviceId)
    {
        if (_suspension is null || _watchdog is null)
        {
            return;
        }

        var grace = TimeSpan.FromSeconds(2L * _options.WakeTimeoutSeconds);
        foreach (var instance in WatchdogInstances(serviceId))
        {
            _suspension.Resume(serviceId, instance, grace);
        }
    }

    private List<string> WatchdogInstances(string serviceId) =>
        _watchdog!.Check().States.Where(s => s.ServiceId == serviceId && s.InstanceId.Length > 0).Select(s => s.InstanceId).ToList();
}
