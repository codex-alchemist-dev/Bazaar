using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// The one hosted service that runs <see cref="WatchdogDetector.TickAsync"/> every <c>watchdog.check_interval_seconds</c>. It only
/// detects. A pass that throws is skipped and tried again; <see cref="WatchdogDetector.LastCheckAt"/> is stamped only by a pass that
/// completes, so a loop that keeps failing shows up as a stalled detector.
/// </summary>
[WatchedLoop(WatchdogDetectorLoop.ServiceId)]
public sealed class WatchdogDetectorLoop(WatchdogDetector detector, IWatchdogClient client, WatchdogOptions options, TimeProvider clock) : BackgroundService
{
    /// <summary>The service id the loop kicks as.</summary>
    public const string ServiceId = "watchdog.detector";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(options.CheckIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await detector.TickAsync(stoppingToken).ConfigureAwait(false);
                client.Kick(ServiceId, "main", WatchdogComponent.ManifestDefinition.Version);
                await Task.Delay(interval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed pass must not end the detector; the stall check reports it.
            catch (Exception)
#pragma warning restore CA1031
            {
                await Task.Delay(interval, clock, stoppingToken).ConfigureAwait(false);
            }
        }
    }
}
