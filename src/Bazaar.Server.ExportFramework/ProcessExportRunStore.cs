using System.Collections.Concurrent;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// Run records kept for the life of the server process. The <c>export_run</c> migration ships with the module; until a Postgres store
/// is registered this store holds the records, so they do not survive a restart (the files expire by retention anyway, section 5.5).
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
