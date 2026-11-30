using Bazaar.Server.Watchdog;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// The one hosted loop (doc 75 section 5.3): every <c>sleepwake.schedule_tick_seconds</c> it wakes due schedule rows and sleeps idle
/// services. It kicks the watchdog as <see cref="ServiceId"/> when the Watchdog module is installed. A pass that throws is skipped; the
/// coordinator stamps its tick in a <c>finally</c>, and liveness reads that stamp.
/// </summary>
[WatchedLoop(SleepWakeLoop.ServiceId)]
public sealed class SleepWakeLoop(
    SleepCoordinator coordinator, SleepScheduler scheduler, SleepWakeOptions options, TimeProvider clock, IWatchdogClient? watchdog = null)
    : BackgroundService
{
    /// <summary>The service id the loop kicks as.</summary>
    public const string ServiceId = "sleep-wake.coordinator";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(options.ScheduleTickSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await scheduler.TickAsync(stoppingToken).ConfigureAwait(false);
                await coordinator.TickAsync(stoppingToken).ConfigureAwait(false);
                watchdog?.Kick(ServiceId, "main", SleepWakeComponent.ManifestDefinition.Version);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // A failed pass must not end the loop; the next pass retries and the liveness stamp shows a stuck one.
            }

            await Task.Delay(interval, clock, stoppingToken).ConfigureAwait(false);
        }
    }
}
