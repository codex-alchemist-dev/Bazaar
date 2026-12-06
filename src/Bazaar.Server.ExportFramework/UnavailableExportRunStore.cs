using Bazaar.Degradation;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// <see cref="IExportRunStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). A run cannot be recorded,
/// so saving throws <see cref="PartUnavailableException"/> and the registry refuses the run before the provider is called; reads are empty.
/// </summary>
public sealed class UnavailableExportRunStore(DegradedPart part) : IExportRunStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask SaveAsync(ExportRunRecord run, CancellationToken ct) => ValueTask.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public ValueTask<ExportRunRecord?> GetAsync(Guid runId, CancellationToken ct) => ValueTask.FromResult<ExportRunRecord?>(null);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ExportRunRecord>> ListByRequesterAsync(Principal requester, int limit, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<ExportRunRecord>>([]);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ExportRunRecord>> ListFinishedBeforeAsync(DateTimeOffset cutoff, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<ExportRunRecord>>([]);
}
