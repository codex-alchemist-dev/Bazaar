using Bazaar.Server.Skimmer.Promotion;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Gc.Skimmer.Postgres;

/// <summary>
/// Runs the <see cref="ForcedWakeSweeper"/> on a timer (doc 13, "Failure"). Each tick asks the sweeper, which does nothing unless live
/// promotion is allowed, so with the default settings the loop only sleeps. A failed sweep is logged and the next tick retries.
/// </summary>
public sealed partial class ForcedWakeHost(
    ForcedWakeSweeper sweeper,
    GcShadowConsumerOptions options,
    ILogger<ForcedWakeHost> logger,
    TimeProvider? time = null) : BackgroundService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Runs one sweep now. Exposed so a test can drive it.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        try
        {
            return await sweeper.RunOnceAsync(options.BatchSize, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSweepFailed(logger, ex);
            return 0;
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, options.ForcedWakeSweepSeconds));
        using var timer = new PeriodicTimer(interval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forced-wake sweep failed; the next tick retries.")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
