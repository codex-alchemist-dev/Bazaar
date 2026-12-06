using Bazaar.Degradation;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// <see cref="ISleepScheduleStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). No schedule exists, so the
/// scheduler has nothing to wake; adding, updating or removing a row throws <see cref="PartUnavailableException"/>.
/// </summary>
public sealed class UnavailableSleepScheduleStore(DegradedPart part) : ISleepScheduleStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask<SleepScheduleEntry> AddAsync(SleepScheduleEntry entry, CancellationToken ct) =>
        ValueTask.FromException<SleepScheduleEntry>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask UpdateAsync(SleepScheduleEntry entry, CancellationToken ct) => ValueTask.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask RemoveAsync(long id, CancellationToken ct) => ValueTask.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SleepScheduleEntry>> ListAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<SleepScheduleEntry>>([]);
}

/// <summary>
/// <see cref="ISleepTransitionStore"/> for a host with no database. History is not kept: an append throws
/// <see cref="PartUnavailableException"/> (the coordinator counts it as a sink failure and carries on) and a read is empty.
/// </summary>
public sealed class UnavailableSleepTransitionStore(DegradedPart part) : ISleepTransitionStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask AppendAsync(SleepTransition transition, CancellationToken ct) => ValueTask.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SleepTransition>> RecentAsync(string serviceId, int count, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<SleepTransition>>([]);
}
