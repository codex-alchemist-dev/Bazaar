using Cdax.Kodo.Incidents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Kodo.Incidents;

/// <summary>
/// Re-applies the freeze after a restart (doc 46 section 16.3: the freeze lifts only at exit). At start it asks the controller to continue
/// every unsettled incident, so a server that restarted inside an incident is frozen again before the incident is closed. A freeze that
/// could not be applied, or a store that could not be read, is tried again every minute. With no controller (no store registered) it does nothing.
/// </summary>
internal sealed partial class IncidentRecoveryService(IServiceProvider services, TimeProvider time, ILogger<IncidentRecoveryService> logger) : BackgroundService
{
    private static readonly TimeSpan _retry = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IncidentController? controller;
        try
        {
            controller = services.GetService<IncidentController>();
        }
        catch (InvalidOperationException)
        {
            controller = null;
        }

        if (controller is null)
        {
            LogIdle(logger);
            return;
        }

        try
        {
            using PeriodicTimer timer = new(_retry, time);
            do
            {
                if (!await RecoverOnceAsync(controller, stoppingToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    /// <summary>Runs one recovery pass. Returns true while something is still pending and the pass should be repeated.</summary>
    internal static async Task<bool> RecoverOnceAsync(IncidentController controller, CancellationToken ct)
    {
        IReadOnlyList<IncidentResult> results = await controller.RecoverAsync(ct).ConfigureAwait(false);
        return results.Any(r => !r.Ok);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The incident recovery pass is idle: no incident controller is registered.")]
    private static partial void LogIdle(ILogger logger);
}
