using System.Collections.Concurrent;
using Cdax.Core;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// The in-memory registry (doc 75 section 5.2): a concurrent map keyed by <c>(serviceId, instanceId)</c>, so a healthy new instance
/// can never vouch for a hung old one. A kick does no database or file I/O. It records only: events are queued here and published by
/// the detector pass, so the hot path never waits on a sink. There is no restart, kill or start method anywhere in this module.
/// </summary>
public sealed class WatchdogRegistry : IWatchdogClient, IWatchdogRegistry, IWatchdogSuspension
{
    /// <summary>Most instances one service may have. An authenticated caller cannot grow the map without bound.</summary>
    public const int MaxInstancesPerService = 64;

    private static readonly Principal _watchdog = Principal.Service(WatchdogSettingNames.ModuleId);

    private readonly ConcurrentDictionary<string, ServiceEntry> _services = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<WatchdogEvent> _pending = new();
    private readonly IKickListener[] _listeners;
    private readonly TimeProvider _clock;
    private readonly WatchdogOptions _options;
    private long _dropped;

    /// <summary>Creates a registry.</summary>
    public WatchdogRegistry(TimeProvider clock, WatchdogOptions options, IEnumerable<IKickListener>? listeners = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _listeners = listeners is null ? [] : [.. listeners];
    }

    /// <summary>Kicks dropped because the service was not registered, or its instance cap was full.</summary>
    public long DroppedKicks => Interlocked.Read(ref _dropped);

    /// <summary>True when the service's descriptor marks its silence as critical (doc 75 section 5.2). False for a service nobody registered.</summary>
    public bool IsCritical(string serviceId) => _services.TryGetValue(serviceId, out var entry) && entry.Descriptor.Critical;

    internal IReadOnlyCollection<ServiceEntry> Services => (IReadOnlyCollection<ServiceEntry>)_services.Values;

    internal bool TryGetService(string serviceId, out ServiceEntry? entry) => _services.TryGetValue(serviceId, out entry);

    internal void DrainEvents(List<WatchdogEvent> into)
    {
        while (_pending.TryDequeue(out var evt))
        {
            into.Add(evt);
        }
    }

    /// <inheritdoc />
    public void Register(WatchedServiceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var module = Principal.Service(RequireId(descriptor.ModuleId, nameof(descriptor)));
        RequireId(descriptor.ServiceId, nameof(descriptor));
        if (descriptor.Mode == InstanceMode.Multi && string.IsNullOrWhiteSpace(descriptor.MultiReason))
        {
            throw new ArgumentException("A Multi service must carry a written MultiReason.", nameof(descriptor));
        }

        var (interval, timeout) = _options.Resolve(descriptor);
        var now = _clock.GetUtcNow();
        var created = false;
        _services.AddOrUpdate(
            descriptor.ServiceId,
            _ =>
            {
                created = true;
                return new ServiceEntry(descriptor, interval, timeout, now);
            },
            (_, existing) => existing.With(descriptor, interval, timeout));
        _pending.Enqueue(new WatchdogEvent(
            WatchdogEventKinds.Registered, descriptor.ServiceId, null, null, null, module, now,
            descriptor.Mode == InstanceMode.Multi ? $"multi: {descriptor.MultiReason}" : created ? "single" : "single (replaced)"));
    }

    /// <inheritdoc />
    public void Kick(string serviceId, string instanceId, string version)
    {
        if (!_services.TryGetValue(serviceId, out var service))
        {
            Interlocked.Increment(ref _dropped);
            return;
        }

        var now = _clock.GetUtcNow();
        var instance = service.Instance(instanceId, now);
        if (instance is null)
        {
            Interlocked.Increment(ref _dropped);
            return;
        }

        var previous = instance.Kick(now, version);
        if (previous is not null)
        {
            _pending.Enqueue(new WatchdogEvent(
                WatchdogEventKinds.VersionChanged, serviceId, instanceId, version, null, _watchdog, now, $"from {previous}"));
        }

        foreach (var listener in _listeners)
        {
            listener.OnKick(new Heartbeat(serviceId, instanceId, version, now));
        }
    }

    /// <inheritdoc />
    public void Retire(string serviceId, string instanceId, Principal by, string reason)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (_services.TryGetValue(serviceId, out var service) && service.Remove(instanceId, out var version))
        {
            _pending.Enqueue(new WatchdogEvent(WatchdogEventKinds.Retired, serviceId, instanceId, version, null, by, _clock.GetUtcNow(), reason));
        }
    }

    /// <inheritdoc />
    public void Suspend(string serviceId, string instanceId, Principal by, string reason)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (_services.TryGetValue(serviceId, out var service) && service.Instance(instanceId, _clock.GetUtcNow()) is { } instance)
        {
            instance.Suspend();
        }
    }

    /// <inheritdoc />
    public void Resume(string serviceId, string instanceId, TimeSpan startupGrace)
    {
        var now = _clock.GetUtcNow();
        if (_services.TryGetValue(serviceId, out var service) && service.Instance(instanceId, now) is { } instance)
        {
            instance.Resume(now, startupGrace < TimeSpan.Zero ? TimeSpan.Zero : startupGrace);
        }
    }

    private static string RequireId(string value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ':' or '/'))
        {
            throw new ArgumentException("An id is 1 to 128 characters with no whitespace, control characters, ':' or '/'.", parameter);
        }

        return value;
    }
}

/// <summary>One registered service: its descriptor, resolved timing and its instances.</summary>
internal sealed class ServiceEntry(WatchedServiceDescriptor descriptor, int kickInterval, int timeout, DateTimeOffset registeredAt)
{
    private readonly ConcurrentDictionary<string, InstanceEntry> _instances = new(StringComparer.Ordinal);

    public WatchedServiceDescriptor Descriptor { get; } = descriptor;

    public int KickIntervalSeconds { get; } = kickInterval;

    public int TimeoutSeconds { get; } = timeout;

    public DateTimeOffset RegisteredAt { get; } = registeredAt;

    /// <summary>A snapshot. ConcurrentDictionary.ToArray locks; enumerating it as an ICollection races a concurrent add and can throw.</summary>
    public KeyValuePair<string, InstanceEntry>[] Instances => _instances.ToArray();

    public ServiceEntry With(WatchedServiceDescriptor next, int interval, int resolvedTimeout)
    {
        var entry = new ServiceEntry(next, interval, resolvedTimeout, RegisteredAt);
        foreach (var (id, instance) in _instances)
        {
            entry._instances[id] = instance;
        }

        return entry;
    }

    public InstanceEntry? Instance(string instanceId, DateTimeOffset now)
    {
        if (_instances.TryGetValue(instanceId, out var existing))
        {
            return existing;
        }

        if (_instances.Count >= WatchdogRegistry.MaxInstancesPerService || string.IsNullOrEmpty(instanceId) || instanceId.Length > 128)
        {
            return null;
        }

        return _instances.GetOrAdd(instanceId, _ => new InstanceEntry());
    }

    public bool Remove(string instanceId, out string version)
    {
        var removed = _instances.TryRemove(instanceId, out var instance);
        version = instance?.Snapshot().Version ?? string.Empty;
        return removed;
    }
}

/// <summary>The mutable state of one instance. A short lock guards the few fields a kick and a detector pass share.</summary>
internal sealed class InstanceEntry
{
    private readonly object _gate = new();
    private DateTimeOffset? _lastKick;
    private DateTimeOffset _resumedAt;
    private DateTimeOffset _startingUntil;
    private string _version = string.Empty;
    private bool _suspended;
    private bool _awaitingKick;

    /// <summary>Records a kick. Returns the previous version when it changed, otherwise null.</summary>
    public string? Kick(DateTimeOffset now, string version)
    {
        lock (_gate)
        {
            var changed = _version.Length > 0 && !string.Equals(_version, version, StringComparison.Ordinal) ? _version : null;
            _lastKick = now;
            _version = version;
            _awaitingKick = false;

            // A kick from a suspended instance means it is running again.
            _suspended = false;
            return changed;
        }
    }

    public void Suspend()
    {
        lock (_gate)
        {
            _suspended = true;
        }
    }

    public void Resume(DateTimeOffset now, TimeSpan grace)
    {
        lock (_gate)
        {
            _suspended = false;
            _awaitingKick = true;
            _resumedAt = now;
            _startingUntil = now + grace;
        }
    }

    public InstanceSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new InstanceSnapshot(_lastKick, _resumedAt, _startingUntil, _version, _suspended, _awaitingKick);
        }
    }
}

internal readonly record struct InstanceSnapshot(
    DateTimeOffset? LastKick, DateTimeOffset ResumedAt, DateTimeOffset StartingUntil, string Version, bool Suspended, bool AwaitingKick);
