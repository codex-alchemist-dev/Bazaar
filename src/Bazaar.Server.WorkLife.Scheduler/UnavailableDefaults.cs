using Bazaar.Degradation;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.WorkLife.Scheduler;

/// <summary>
/// <see cref="IAgentScheduleSource"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). No agent has a
/// schedule, so the scheduler has nothing to move between states.
/// </summary>
public sealed class UnavailableAgentScheduleSource(DegradedPart part) : IAgentScheduleSource
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AgentShiftEntry>> ListAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<AgentShiftEntry>>([]);
}

/// <summary>
/// <see cref="IAvailabilityStateStore"/> for a host with no database. Nothing is remembered: a load finds no state and a save throws
/// <see cref="PartUnavailableException"/>.
/// </summary>
public sealed class UnavailableAvailabilityStateStore(DegradedPart part) : IAvailabilityStateStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask<AvailabilityMachineState?> LoadAsync(Guid agentId, CancellationToken ct) => ValueTask.FromResult<AvailabilityMachineState?>(null);

    /// <inheritdoc />
    public ValueTask SaveAsync(Guid agentId, AvailabilityMachineState state, CancellationToken ct) =>
        ValueTask.FromException(new PartUnavailableException(Part));
}
