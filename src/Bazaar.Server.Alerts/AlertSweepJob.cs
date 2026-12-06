using Cdax.Jobs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Alerts;

/// <summary>
/// The Jobs handler for the reminder sweep (docs/design/96 section 6). The Jobs module owns leasing and retry; this module holds no
/// queue of its own. The component registers a <see cref="RecurringJob"/> of this kind every minute.
/// </summary>
public sealed class AlertSweepJobHandler(AlertReminderSweep? sweep) : IJobHandler
{
    public const string JobKind = "alerts.sweep";

    public string Kind => JobKind;

    public async Task HandleAsync(JobRecord job, CancellationToken ct)
    {
        // No sweep without the store provider (doc 96 section 9): the job completes and the module health says the store is not wired.
        if (sweep is not null)
        {
            await sweep.RunAsync(ct).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The degraded path without the Jobs module (doc 96 section 9): an in-process timer. It does nothing when a job store is present.
/// Reminders may be late after a restart, because nothing persists the schedule; the next pass still finds every due alert.
/// </summary>
public sealed class AlertSweepFallbackService(IServiceProvider services, ILogger<AlertSweepFallbackService>? logger = null) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService(typeof(IJobStore)) is not null || services.GetService(typeof(IAlertStore)) is null)
        {
            return;
        }

        var sweep = (AlertReminderSweep)services.GetService(typeof(AlertReminderSweep))!;

        if (logger is not null) AlertLog.NoJobs(logger);
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await sweep.RunAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null) AlertLog.TickFailed(logger, ex);
            }
        }
    }
}
