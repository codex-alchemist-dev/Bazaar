using Bazaar.Degradation;

namespace Bazaar.Server.AgentSafety.Drill;

/// <summary>Names the drill part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class DrillDegradation
{
    /// <summary>What the result store needs: a database, through the drill Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the kill switch drill Postgres provider";

    /// <summary>Builds the degraded part and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new("agent-safety", "drill-results", [DurableStoreNeed]);
        (sp.GetService(typeof(IDegradedParts)) as IDegradedParts)?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IDrillResultStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback in a default install).
/// No run is remembered: <see cref="LatestAsync"/> finds none and <see cref="AddAsync"/> throws <see cref="PartUnavailableException"/>.
/// The scheduler does not run a drill whose result could not be kept.
/// </summary>
public sealed class UnavailableDrillResultStore(DegradedPart part) : IDrillResultStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task AddAsync(DrillResult result, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<DrillResult?> LatestAsync(CancellationToken ct = default) => Task.FromResult<DrillResult?>(null);
}
