using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Settings;
using Cdax.Jobs;
using Cdax.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Skimmer.Retention;

/// <summary>
/// The retention sweep for the Skimmer's derived tables (doc 13, "Retention" [PROPOSED]): <c>gate_labels</c> then <c>wake_decisions</c>.
/// It never touches the GC log. Both settings default to 0, which keeps every row, so nothing changes until an operator sets a value.
/// A non-zero value is clamped up to <see cref="SkimmerRetention.MinDays"/>. A label is deleted only when it and its decision are older
/// than the label cutoff, so the labels of a recent decision survive intact for the promotion-gate measurement; a decision is deleted
/// only once it carries no label. Without a settings store or a retention store the sweep does nothing. Work runs in batches of
/// <see cref="BatchSize"/>, at most <see cref="MaxBatchesPerRun"/> per table per run, and the counts are logged. Idempotent.
/// </summary>
public sealed partial class SkimmerRetentionJobHandler(
    ISkimmerRetentionStore? store,
    ISettingStore? settings,
    TimeProvider timeProvider,
    ILogger<SkimmerRetentionJobHandler>? logger = null) : IJobHandler
{
    /// <summary>The <c>job.kind</c> the poller enqueues on the sweep cadence.</summary>
    public const string JobKind = "skimmer.retention";

    /// <summary>Rows deleted per statement.</summary>
    public const int BatchSize = 500;

    /// <summary>Upper bound of statements per table per run, so one run stays short; the next run continues.</summary>
    public const int MaxBatchesPerRun = 100;

    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    [LoggerMessage(Level = LogLevel.Information, Message = "Skimmer retention removed {Labels} gate labels (older than {LabelCutoff}) and {Decisions} wake decisions (older than {DecisionCutoff}).")]
    private static partial void LogPruned(ILogger logger, int labels, DateTimeOffset? labelCutoff, int decisions, DateTimeOffset? decisionCutoff);

    /// <inheritdoc />
    public string Kind => JobKind;

    /// <inheritdoc />
    public async Task HandleAsync(JobRecord job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        await SweepAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Runs one sweep and returns the numbers of labels and decisions removed. Exposed for tests.</summary>
    public async Task<(int Labels, int Decisions)> SweepAsync(CancellationToken ct)
    {
        if (store is null || settings is null)
        {
            return (0, 0);
        }

        var now = timeProvider.GetUtcNow();
        var labelCutoff = Cutoff(now, await settings.GetAsync(SkimmerSettings.GateLabelsRetentionDaysKey, cancellationToken: ct).ConfigureAwait(false));
        var decisionCutoff = Cutoff(now, await settings.GetAsync(SkimmerSettings.WakeDecisionsRetentionDaysKey, cancellationToken: ct).ConfigureAwait(false));

        var labels = 0;
        if (labelCutoff is { } lc)
        {
            labels = await DrainAsync((n, t) => store.PruneLabelsAsync(lc, n, t), ct).ConfigureAwait(false);
        }

        var decisions = 0;
        if (decisionCutoff is { } dc)
        {
            decisions = await DrainAsync((n, t) => store.PruneDecisionsAsync(dc, n, t), ct).ConfigureAwait(false);
        }

        if (labels > 0 || decisions > 0)
        {
            LogPruned(_log, labels, labelCutoff, decisions, decisionCutoff);
        }

        return (labels, decisions);
    }

    private static DateTimeOffset? Cutoff(DateTimeOffset now, int days) =>
        days <= 0 ? null : now.AddDays(-Math.Max(days, SkimmerRetention.MinDays));

    private static async Task<int> DrainAsync(Func<int, CancellationToken, Task<int>> prune, CancellationToken ct)
    {
        var total = 0;
        for (var i = 0; i < MaxBatchesPerRun; i++)
        {
            var n = await prune(BatchSize, ct).ConfigureAwait(false);
            total += n;
            if (n < BatchSize)
            {
                break;
            }
        }

        return total;
    }
}
