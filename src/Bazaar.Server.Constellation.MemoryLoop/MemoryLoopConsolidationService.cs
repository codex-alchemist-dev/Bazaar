using Bazaar.Server.Constellation.Memory.Consolidation;
using Bazaar.Server.WorkLife;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// One consolidation run for one agent plus its visible report (docs/design/08-memory-system.md section 7.1). Runs <see cref="ConsolidationRunner"/>
/// under the install's caps and posts the maintenance report as a message in the agent's home GC. A run that found nothing to read posts nothing; every
/// other end, failures included, is said where people can read it. A report that cannot be posted is logged and not retried beyond one second
/// attempt: the run itself is already committed or abandoned.
/// </summary>
public sealed class MemoryLoopConsolidationService(
    ConsolidationRunner runner,
    IAgentHomeGcPoster poster,
    MemoryLoopOptions options,
    ILogger<MemoryLoopConsolidationService>? logger = null)
{
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>Runs consolidation for the agent and posts the report. Returns the runner's report.</summary>
    public async Task<ConsolidationReport> RunAsync(Guid agentId, CancellationToken ct)
    {
        var report = await runner.RunAsync(
            agentId.ToString("D"),
            new ConsolidationOptions(options.MaxMinutes, options.MaxTokens, options.Route),
            ct).ConfigureAwait(false);

        if (MaintenanceReportText.IsQuiet(report))
        {
            return report;
        }

        var key = $"consolidation:{agentId:D}:{Guid.NewGuid():N}";
        var text = MaintenanceReportText.Compose(report);
        try
        {
            var outcome = await poster.PostAsync(agentId, key, text, ct).ConfigureAwait(false);
            if (outcome == HomeGcPostOutcome.Failed)
            {
                outcome = await poster.PostAsync(agentId, key, text, ct).ConfigureAwait(false);
            }

            if (outcome != HomeGcPostOutcome.Posted)
            {
                ReportNotPosted(agentId, outcome);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            ReportFailed(ex, agentId);
        }

        return report;
    }

    private void ReportNotPosted(Guid agentId, HomeGcPostOutcome outcome) =>
        MemoryLoopLog.ReportNotPosted(_log, agentId, outcome);

    private void ReportFailed(Exception ex, Guid agentId) =>
        MemoryLoopLog.ReportFailed(_log, ex, agentId);
}

internal static partial class MemoryLoopLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The memory maintenance report for agent {AgentId} was not posted ({Outcome}).")]
    public static partial void ReportNotPosted(ILogger logger, Guid agentId, HomeGcPostOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The memory maintenance report for agent {AgentId} could not be posted.")]
    public static partial void ReportFailed(ILogger logger, Exception exception, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Memory consolidation for agent {AgentId} failed; its episodes stay for the next run.")]
    public static partial void RunFailed(ILogger logger, Exception exception, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Memory consolidation is on but {Missing} is not registered; no pass will run.")]
    public static partial void NotAvailable(ILogger logger, string missing);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The consolidation queue is full; the job for agent {AgentId} is dropped and the next rest picks the backlog up.")]
    public static partial void QueueFull(ILogger logger, Guid agentId);
}
