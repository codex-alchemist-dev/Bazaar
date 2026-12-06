using Bazaar.Degradation;
using Bazaar.Server.Health.Metrics;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Health;

// Stand-ins for the durable health stores when the host has no database (owner, 2026-12-06: no in-memory fallback in a default
// install). Reads are empty, so a dashboard shows no data; writes throw PartUnavailableException, so nothing is silently lost.

/// <summary>Names a health part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class HealthDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "health";

    /// <summary>What the durable stores need: a database, through the Health Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the Health Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new(Module, part, [DurableStoreNeed]);
        sp.GetService<IDegradedParts>()?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary><see cref="IMetricStore"/> for a host with no database. Queries are empty; an upsert throws <see cref="PartUnavailableException"/>.</summary>
public sealed class UnavailableMetricStore : IMetricStore
{
    /// <summary>Creates the stand-in for a given degraded part (tests).</summary>
    public UnavailableMetricStore(DegradedPart part) => Part = part ?? throw new ArgumentNullException(nameof(part));

    /// <summary>Creates the stand-in at resolution and reports the missing database to health.</summary>
    public UnavailableMetricStore(IServiceProvider services) : this(HealthDegradation.Report(services, "metric-store"))
    {
    }

    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; }

    /// <inheritdoc />
    public Task<int> UpsertAsync(IReadOnlyList<MetricSample> samples, CancellationToken cancellationToken = default) =>
        Task.FromException<int>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<MetricSample>> QueryAsync(string projectId, string metric, DateOnly fromDay, DateOnly toDay, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MetricSample>>([]);
}

/// <summary><see cref="IHealthReportStore"/> for a host with no database. Reads are empty; a put throws <see cref="PartUnavailableException"/>.</summary>
public sealed class UnavailableHealthReportStore : IHealthReportStore
{
    /// <summary>Creates the stand-in for a given degraded part (tests).</summary>
    public UnavailableHealthReportStore(DegradedPart part) => Part = part ?? throw new ArgumentNullException(nameof(part));

    /// <summary>Creates the stand-in at resolution and reports the missing database to health.</summary>
    public UnavailableHealthReportStore(IServiceProvider services) : this(HealthDegradation.Report(services, "report-store"))
    {
    }

    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; }

    /// <inheritdoc />
    public Task PutAsync(HealthReport report, CancellationToken cancellationToken = default) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<HealthReport>> ListAsync(string projectId, DateOnly day, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<HealthReport>>([]);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <inheritdoc />
    public Task<int> PruneBeforeAsync(DateOnly cutoff, CancellationToken cancellationToken = default) => Task.FromResult(0);
}
