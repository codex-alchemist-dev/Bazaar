using Bazaar.Degradation;

namespace Bazaar.Server.AgentSafety.AutoContainment;

/// <summary>Names an agent-safety part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class AgentSafetyDegradation
{
    /// <summary>What the durable stores need: a database, through the agent-safety Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the agent-safety Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new("agent-safety", part, [DurableStoreNeed]);
        (sp.GetService(typeof(IDegradedParts)) as IDegradedParts)?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IContainmentRecordStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback in a default install).
/// Nothing is remembered: reads find no record, a write throws <see cref="PartUnavailableException"/>. Containment itself still
/// engages (the service treats a failed record write as "contained, no undo window"), so the stop is never weakened.
/// </summary>
public sealed class UnavailableContainmentRecordStore(DegradedPart part) : IContainmentRecordStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<bool> TryAddAsync(ContainmentRecord record, CancellationToken ct = default) =>
        Task.FromException<bool>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<ContainmentRecord?> GetLatestAsync(string agentId, CancellationToken ct = default) => Task.FromResult<ContainmentRecord?>(null);

    /// <inheritdoc />
    public Task<bool> TryTransitionAsync(Guid id, ContainmentRecordState expected, ContainmentRecordState target, CancellationToken ct = default) =>
        Task.FromResult(false);

    /// <inheritdoc />
    public Task<int> ExpireDueAsync(DateTimeOffset now, CancellationToken ct = default) => Task.FromResult(0);
}
