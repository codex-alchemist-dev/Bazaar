using Bazaar.Degradation;

namespace Bazaar.Server.HardwareProbe;

/// <summary>
/// <see cref="IHardwareProfileStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). Nothing is remembered:
/// reads answer empty and every write throws <see cref="PartUnavailableException"/>, so a probe is refused instead of kept in process memory.
/// </summary>
public sealed class UnavailableHardwareProfileStore(DegradedPart part) : IHardwareProfileStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<HardwareProfile?> LatestAsync(string deviceId, CancellationToken ct) => Task.FromResult<HardwareProfile?>(null);

    /// <inheritdoc />
    public Task SaveAsync(HardwareProfile profile, IReadOnlyDictionary<string, int> providerFacts, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, int>> ProviderFactsAsync(string deviceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());

    /// <inheritdoc />
    public Task AddDriftAsync(DriftEvent e, CancellationToken ct) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<DriftEvent>> OpenDriftAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DriftEvent>>([]);

    /// <inheritdoc />
    public Task<bool> AcknowledgeAsync(Guid eventId, CancellationToken ct) => Task.FromResult(false);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<HardwareAxis, HardwareTier>> OverridesAsync(string deviceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<HardwareAxis, HardwareTier>>(new Dictionary<HardwareAxis, HardwareTier>());

    /// <inheritdoc />
    public Task SetOverrideAsync(string deviceId, HardwareAxis axis, HardwareTier? tier, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(Part));
}
