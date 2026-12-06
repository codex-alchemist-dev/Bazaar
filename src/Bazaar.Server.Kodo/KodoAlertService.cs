using Cdax.Kodo.Responder;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Kodo;

/// <summary>
/// Runs Kodo's <see cref="AlertRouter"/> and <see cref="AlertDispatcher"/> inside Bazaar (doc 46 sections 13.4, 16.1 and 16.8). The router
/// is thread-safe (every public member takes its own short lock, Kodo #18) and is the one shared instance: the monitor, the timer, the Alert
/// module's acknowledgement and the incident notifier all call it, so dedupe, grouping, rate limits and breakers are shared (section 16.9).
/// No extra gate is held here: it would only serialise channel I/O across callers, and the router already makes each decision atomic.
/// The monitor raises alerts, a timer flushes groups and escalates, and the Alert module's
/// acknowledgement reaches the router through <see cref="AcknowledgeAsync"/>. Nothing here throws into a caller: a failed alert is logged
/// and dropped, so alerting never stops a health pass.
/// </summary>
public sealed partial class KodoAlertService(AlertRouter router, AlertDispatcher dispatcher, ILogger<KodoAlertService> logger)
{
    /// <summary>Routes one alert and sends what the router allows. Returns the router's answer, or null when the alert could not be handled.</summary>
    public async Task<AlertRouteResult?> RaiseAsync(KodoAlert alert, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alert);
        try
        {
            AlertRouteResult routed = router.Route(alert);
            await SendAsync(routed.Deliveries, cancellationToken).ConfigureAwait(false);
            return routed;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogRaiseFailed(logger, error);
            return null;
        }
    }

    /// <summary>Flushes expired groups as one summary alert each, then escalates critical alerts nobody acknowledged (section 16.1). Call it on a timer.</summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (AlertRouteResult summary in router.FlushGroups())
            {
                await SendAsync(summary.Deliveries, cancellationToken).ConfigureAwait(false);
            }

            foreach (AlertEscalation escalation in router.Escalate())
            {
                await SendAsync(escalation.Deliveries, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogTickFailed(logger, error);
        }
    }

    /// <summary>The owner acknowledged or resolved the alert elsewhere (the Alert module): stop escalating it. False when none was waiting.</summary>
    public Task<bool> AcknowledgeAsync(string fingerprint, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(fingerprint);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(router.Acknowledge(fingerprint));
    }

    private async Task SendAsync(IReadOnlyList<AlertDelivery> deliveries, CancellationToken cancellationToken)
    {
        if (deliveries.Count > 0)
        {
            await dispatcher.DispatchAsync(deliveries, cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Kodo alert could not be routed or sent; it is dropped.")]
    private static partial void LogRaiseFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Kodo alert tick failed and will run again.")]
    private static partial void LogTickFailed(ILogger logger, Exception error);
}

/// <summary>Drives <see cref="KodoAlertService.TickAsync"/> on a timer so groups flush and unacknowledged critical alerts escalate.</summary>
internal sealed class KodoAlertTickService(KodoAlertService alerts, TimeProvider time) : BackgroundService
{
    /// <summary>How often groups flush and escalations are checked.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using PeriodicTimer timer = new(Interval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await alerts.TickAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }
}

/// <summary>
/// When the owner acknowledges or resolves a Kodo alert in the Alert module, stops Kodo's router escalating it (doc 46 section 16.1, doc 96
/// section 2 row 1). The service is looked up lazily: the Alert service builds its subscribers first, and the Kodo channel publishes
/// into the Alert service, so a constructor dependency would be a cycle.
/// </summary>
public sealed class KodoAlertAcknowledgeSubscriber(IServiceProvider services) : Bazaar.Server.Alerts.IAlertSubscriber
{
    public async ValueTask OnAlertChangedAsync(Bazaar.Server.Alerts.AlertRecord alert, Bazaar.Server.Alerts.AlertEvent change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        ArgumentNullException.ThrowIfNull(change);
        if (alert.Producer != KodoAlertChannel.Producer || change.Kind is not ("acknowledged" or "resolved"))
        {
            return;
        }

        if (services.GetService(typeof(KodoAlertService)) is KodoAlertService service)
        {
            await service.AcknowledgeAsync(alert.Fingerprint, ct).ConfigureAwait(false);
        }
    }
}
