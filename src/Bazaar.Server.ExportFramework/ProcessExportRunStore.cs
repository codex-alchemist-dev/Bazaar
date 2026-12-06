using System.Collections.Concurrent;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// A test fake: no composition registers it. Run records kept for the life of the server process. The <c>export_run</c> migration ships with the module;
/// with no database the host registers <see cref="UnavailableExportRunStore"/> instead (owner, 2026-12-06).
/// </summary>
public sealed class ProcessExportRunStore : IExportRunStore
{
    private readonly ConcurrentDictionary<Guid, ExportRunRecord> _runs = new();

    /// <inheritdoc />
    public ValueTask SaveAsync(ExportRunRecord run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        _runs[run.RunId] = run;
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<ExportRunRecord?> GetAsync(Guid runId, CancellationToken ct) =>
        ValueTask.FromResult(_runs.TryGetValue(runId, out var run) ? run : null);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ExportRunRecord>> ListByRequesterAsync(Principal requester, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requester);
        IReadOnlyList<ExportRunRecord> list =
        [
            .. _runs.Values.Where(r => r.Requester.Equals(requester)).OrderByDescending(r => r.StartedAt).Take(Math.Max(0, limit)),
        ];
        return ValueTask.FromResult(list);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ExportRunRecord>> ListFinishedBeforeAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        IReadOnlyList<ExportRunRecord> list =
        [
            .. _runs.Values.Where(r => r.State == ExportRunState.Complete && r.FinishedAt is { } at && at < cutoff).OrderBy(r => r.FinishedAt),
        ];
        return ValueTask.FromResult(list);
    }
}
