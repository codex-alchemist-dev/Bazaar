using Bazaar.Degradation;
using Bazaar.Server.GeneticMemory.Abstractions;

namespace Bazaar.Server.GeneticMemory;

/// <summary>Names the Genetic Memory part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class GeneticMemoryDegradation
{
    /// <summary>What the review queue needs: a database, through the Genetic Memory Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the Genetic Memory Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new("genetic-memory", part, [DurableStoreNeed]);
        (sp.GetService(typeof(IDegradedParts)) as IDegradedParts)?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IGmtLedger"/> for a host with no database (owner, 2026-12-06: no in-memory fallback in a default install). The review
/// queue is empty and nothing can be staged: <see cref="AddAsync"/> and <see cref="UpdateAsync"/> throw
/// <see cref="PartUnavailableException"/>, so no lesson is staged that an owner review could not later find.
/// </summary>
public sealed class UnavailableGmtLedger(DegradedPart part) : IGmtLedger
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task AddAsync(GmtCandidate candidate, CancellationToken ct) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<GmtCandidate?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult<GmtCandidate?>(null);

    /// <inheritdoc />
    public Task<bool> UpdateAsync(GmtCandidate candidate, CancellationToken ct) => Task.FromException<bool>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<GmtCandidate>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<GmtCandidate>>([]);
}
