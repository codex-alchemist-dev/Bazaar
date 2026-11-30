using Bazaar.Server.Gateway.Usage;
using Cdax.Jobs;

namespace Bazaar.Server.Observatory;

/// <summary>Writes the <c>usage_hour</c> rollup (doc 23, Usage accounting). Postgres implements it; tests use fakes.</summary>
public interface IUsageHourStore
{
    /// <summary>
    /// Makes the hours in <c>[from, until)</c> equal <paramref name="rows"/>: rows are upserted and any stored row in that window
    /// that is not in <paramref name="rows"/> is removed, in one transaction, so a rerun gives the same result and a
    /// retention soft delete is reflected. Hours before <paramref name="from"/> are never touched (they are final).
    /// </summary>
    ValueTask ReplaceWindowAsync(DateTimeOffset from, DateTimeOffset until, IReadOnlyList<UsageHourRow> rows, CancellationToken ct);
}

/// <summary>Reads the <c>usage_hour</c> rollup for the dashboard.</summary>
public interface IUsageHourReader
{
    /// <summary>Rows whose hour is in <c>[from, until)</c>.</summary>
    ValueTask<IReadOnlyList<UsageHourRow>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct);
}

/// <summary>
/// The <c>observatory.usage_rollup</c> job (doc 23, "usage_hour rollups are rebuilt for the last two hours on each run"). It reads
/// <c>gw_usage</c> from <see cref="UsageRollup.WindowStart"/> to the end of the current hour, builds the rows with
/// <see cref="UsageRollup.Build"/> and replaces that window. Idempotent: a rerun, or a run on a second host, writes the same rows.
/// </summary>
public sealed class UsageRollupJobHandler(IUsageReader usage, IUsageHourStore store, TimeProvider clock) : IJobHandler
{
    /// <summary>The <c>job.kind</c> the poller enqueues.</summary>
    public const string JobKind = "observatory.usage_rollup";

    /// <summary>How often the rollup is enqueued. The rebuild window is two hours, so a few missed runs lose nothing.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <inheritdoc />
    public string Kind => JobKind;

    /// <inheritdoc />
    public async Task HandleAsync(JobRecord job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        await RunAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Runs one rollup and returns the rows written.</summary>
    public async ValueTask<IReadOnlyList<UsageHourRow>> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var from = UsageRollup.WindowStart(now);
        var to = UsageRollup.FloorToHour(now).AddHours(1);
        var records = await usage.ReadRangeAsync(from, to, ct).ConfigureAwait(false);
        var rows = UsageRollup.Build(records, from, to);
        await store.ReplaceWindowAsync(from, to, rows, ct).ConfigureAwait(false);
        return rows;
    }
}
