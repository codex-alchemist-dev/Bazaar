using Cdax.Kodo.Sentinel;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// The sentinel's run loop (doc 46 sections 5.2, 7.1 and 7.8). It checks the active slot with <see cref="SlotSwitcher.StartAsync"/>,
/// starts Kodo from it, restarts it with the backoff schedule, and stops restarting on a crash loop. A sealed or failing sentinel never
/// starts Kodo: it keeps the status file true and waits, so the service manager's recovery actions stay the last line.
/// </summary>
public sealed partial class SentinelWorker(
    SlotSwitcher switcher,
    IKodoRunner runner,
    CrashLoopDetector crashLoop,
    ISentinelStatusFile statusFile,
    ISentinelJournal journal,
    TimeProvider time,
    ILogger<SentinelWorker> logger) : BackgroundService
{
    /// <summary>The status cause when the crash-loop rule trips.</summary>
    public const string CrashLoopCause = "crash_loop";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            SentinelStatus status = await switcher.StartAsync(stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                if (status.Phase != SentinelPhases.Running || status.ActiveSlot is not { } slot)
                {
                    LogNotStarting(logger, status.Phase, status.Cause ?? "none");
                    await Task.Delay(Timeout.InfiniteTimeSpan, time, stoppingToken).ConfigureAwait(false);
                    return;
                }

                if (crashLoop.RecordStart())
                {
                    Trip(status, slot);
                    await Task.Delay(Timeout.InfiniteTimeSpan, time, stoppingToken).ConfigureAwait(false);
                    return;
                }

                DateTimeOffset startedAt = time.GetUtcNow();
                KodoRunResult run = await runner.RunUntilExitAsync(slot, stoppingToken).ConfigureAwait(false);
                RestartDecision decision = switcher.RecordKodoExit(startedAt, time.GetUtcNow());
                LogExited(logger, slot, run.Started, run.ExitCode, decision.Delay.TotalSeconds);
                await Task.Delay(decision.Delay, time, stoppingToken).ConfigureAwait(false);
                status = await switcher.StartAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The service is stopping. Kodo was stopped with it.
        }
    }

    private void Trip(SentinelStatus status, string slot)
    {
        SentinelStatus failing = status with
        {
            Phase = SentinelPhases.Failing,
            Cause = CrashLoopCause,
            Detail = "Kodo is restarting too often; the sentinel stopped restarting it.",
        };
        statusFile.Replace(SentinelStatusCodec.Encode(failing));
        journal.Append(new SentinelJournalEvent(time.GetUtcNow(), "sentinel.crash_loop", slot, null, CrashLoopCause, null));
        LogCrashLoop(logger, slot);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The sentinel is {Phase} (cause {Cause}) and will not start Kodo.")]
    private static partial void LogNotStarting(ILogger logger, string phase, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kodo from {Slot} ended (started {Started}, exit code {ExitCode}); restarting in {DelaySeconds} s.")]
    private static partial void LogExited(ILogger logger, string slot, bool started, int? exitCode, double delaySeconds);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Crash loop: Kodo from {Slot} keeps restarting. The sentinel stopped restarting it.")]
    private static partial void LogCrashLoop(ILogger logger, string slot);
}
