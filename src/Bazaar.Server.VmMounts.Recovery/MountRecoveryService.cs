using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.VmMounts.Recovery;

/// <summary>Runs <see cref="MountRecoveryPass"/> once at startup (crash recovery) and then on the configured interval.</summary>
internal sealed class MountRecoveryService(MountRecoveryPass pass, MountRecoveryOptions options, TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            return;
        }

        var startup = true;
        using var timer = new PeriodicTimer(options.Interval, time);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await pass.RunAsync(startup, stoppingToken).ConfigureAwait(false);
                startup = false;
                if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
