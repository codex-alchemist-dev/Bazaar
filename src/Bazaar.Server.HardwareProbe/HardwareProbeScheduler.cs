using Cdax.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.HardwareProbe;

/// <summary>
/// Probes at server start (so drift against the stored profile is seen) and then every <c>hardware.reprobe_hours</c> (doc 74 section
/// 5.5). Zero disables the schedule, never the start probe. The actor is <c>system:hardware-probe</c>. A failed probe is logged and
/// retried at the next interval; it never stops the host.
/// </summary>
public sealed class HardwareProbeScheduler(
    HardwareProbeService service,
    ISettingStore? settings = null,
    TimeProvider? clock = null,
    ILogger<HardwareProbeScheduler>? logger = null) : BackgroundService
{
    /// <summary>How often a disabled schedule re-reads the setting.</summary>
    internal static readonly TimeSpan DisabledRecheck = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunOnceAsync(stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            var hours = await ReadHoursAsync(stoppingToken).ConfigureAwait(false);
            var delay = hours <= 0 ? DisabledRecheck : TimeSpan.FromHours(hours);
            try
            {
                await Task.Delay(delay, _clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (hours > 0)
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            await service.ProbeAsync(HardwareProbeService.SchedulerPrincipal, DeviceClass.Server, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (logger is not null)
            {
                HardwareLog.ScheduledProbeFailed(logger, ex.GetType().Name);
            }
        }
    }

    private async Task<int> ReadHoursAsync(CancellationToken ct)
    {
        if (settings is null)
        {
            return HardwareSettings.ReprobeHours.Default;
        }

        try
        {
            return await settings.GetAsync(HardwareSettings.ReprobeHours, string.Empty, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidSettingValueException or InvalidOperationException)
        {
            return HardwareSettings.ReprobeHours.Default;
        }
    }
}
