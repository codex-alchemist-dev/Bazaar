using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Hive;

/// <summary>
/// Runs <see cref="HiveBatchRunner.RunOnceAsync"/> at start and then every <see cref="HiveBatchOptions.Interval"/> (nightly by default).
/// The runner is resolved on each pass, so a host without the memory or Vault services logs a warning instead of failing startup. A
/// failed run is logged and the loop carries on; only cancellation ends it.
/// </summary>
public sealed class HiveBatchService(
    Func<HiveBatchRunner> runnerFactory,
    HiveBatchOptions options,
    TimeProvider? clock = null,
    ILogger<HiveBatchService>? logger = null) : BackgroundService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var run = await runnerFactory().RunOnceAsync(stoppingToken).ConfigureAwait(false);
                if (!run.Skipped)
                {
                    HiveBatchLog.RunCompleted(logger, run.Submitted, run.Held, run.Released.Count);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The loop must outlive any one failed batch.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                HiveBatchLog.RunFailed(logger, ex);
            }

            try
            {
                await Task.Delay(options.Interval, _clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}

internal static partial class HiveBatchLog
{
    public static void RunCompleted(ILogger? logger, int submitted, int held, int released)
    {
        if (logger is not null) RunCompletedCore(logger, submitted, held, released);
    }

    public static void RunFailed(ILogger? logger, Exception ex)
    {
        if (logger is not null) RunFailedCore(logger, ex);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Hive batch: {Submitted} lessons submitted, {Held} held, {Released} copies released.")]
    private static partial void RunCompletedCore(ILogger logger, int submitted, int held, int released);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hive batch failed; retrying at the next interval.")]
    private static partial void RunFailedCore(ILogger logger, Exception ex);
}
