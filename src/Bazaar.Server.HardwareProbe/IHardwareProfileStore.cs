namespace Bazaar.Server.HardwareProbe;

/// <summary>
/// Persistence of profiles, drift events and tier overrides (doc 74 section 6.5, namespace <c>hardware_probe</c>). The shipped
/// implementation is in memory; the SQL it maps to is <c>Sql/components/hardware_probe</c>.
/// </summary>
public interface IHardwareProfileStore
{
    /// <summary>The latest profile of a device, or null.</summary>
    Task<HardwareProfile?> LatestAsync(string deviceId, CancellationToken ct);

    /// <summary>Saves a profile with the number of facts each provider contributed in that run.</summary>
    Task SaveAsync(HardwareProfile profile, IReadOnlyDictionary<string, int> providerFacts, CancellationToken ct);

    /// <summary>Facts per provider in the latest run of a device.</summary>
    Task<IReadOnlyDictionary<string, int>> ProviderFactsAsync(string deviceId, CancellationToken ct);

    /// <summary>Appends a drift event.</summary>
    Task AddDriftAsync(DriftEvent e, CancellationToken ct);

    /// <summary>Unacknowledged drift events.</summary>
    Task<IReadOnlyList<DriftEvent>> OpenDriftAsync(CancellationToken ct);

    /// <summary>Acknowledges one event. False when it is unknown or already acknowledged.</summary>
    Task<bool> AcknowledgeAsync(Guid eventId, CancellationToken ct);

    /// <summary>Tier overrides pinned for a device.</summary>
    Task<IReadOnlyDictionary<HardwareAxis, HardwareTier>> OverridesAsync(string deviceId, CancellationToken ct);

    /// <summary>Pins an axis, or clears the pin when <paramref name="tier"/> is null.</summary>
    Task SetOverrideAsync(string deviceId, HardwareAxis axis, HardwareTier? tier, CancellationToken ct);
}

/// <summary>
/// A process-local <see cref="IHardwareProfileStore"/>, a test fake only: no composition registers it. Thread safe, not durable.
/// The durable store is the Postgres one; with no database the host registers <see cref="UnavailableHardwareProfileStore"/> (owner, 2026-12-06).
/// </summary>
public sealed class ProcessLocalHardwareProfileStore : IHardwareProfileStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, HardwareProfile> _latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyDictionary<string, int>> _providerFacts = new(StringComparer.Ordinal);
    private readonly List<(DriftEvent Event, bool Acknowledged)> _drift = [];
    private readonly Dictionary<(string Device, HardwareAxis Axis), HardwareTier> _overrides = [];

    /// <inheritdoc />
    public Task<HardwareProfile?> LatestAsync(string deviceId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult(_latest.GetValueOrDefault(deviceId));
        }
    }

    /// <inheritdoc />
    public Task SaveAsync(HardwareProfile profile, IReadOnlyDictionary<string, int> providerFacts, CancellationToken ct)
    {
        lock (_gate)
        {
            _latest[profile.DeviceId] = profile;
            _providerFacts[profile.DeviceId] = new Dictionary<string, int>(providerFacts, StringComparer.Ordinal);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, int>> ProviderFactsAsync(string deviceId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult(_providerFacts.GetValueOrDefault(deviceId) ?? new Dictionary<string, int>());
        }
    }

    /// <inheritdoc />
    public Task AddDriftAsync(DriftEvent e, CancellationToken ct)
    {
        lock (_gate)
        {
            _drift.Add((e, false));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DriftEvent>> OpenDriftAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<DriftEvent>>([.. _drift.Where(d => !d.Acknowledged).Select(d => d.Event)]);
        }
    }

    /// <inheritdoc />
    public Task<bool> AcknowledgeAsync(Guid eventId, CancellationToken ct)
    {
        lock (_gate)
        {
            var i = _drift.FindIndex(d => d.Event.EventId == eventId && !d.Acknowledged);
            if (i < 0)
            {
                return Task.FromResult(false);
            }

            _drift[i] = (_drift[i].Event, true);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<HardwareAxis, HardwareTier>> OverridesAsync(string deviceId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyDictionary<HardwareAxis, HardwareTier>>(
                _overrides.Where(o => o.Key.Device == deviceId).ToDictionary(o => o.Key.Axis, o => o.Value));
        }
    }

    /// <inheritdoc />
    public Task SetOverrideAsync(string deviceId, HardwareAxis axis, HardwareTier? tier, CancellationToken ct)
    {
        lock (_gate)
        {
            if (tier is { } t)
            {
                _overrides[(deviceId, axis)] = t;
            }
            else
            {
                _overrides.Remove((deviceId, axis));
            }
        }

        return Task.CompletedTask;
    }
}
