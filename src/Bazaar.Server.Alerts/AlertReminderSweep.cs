using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Alerts;

/// <summary>
/// One pass over the live alerts (docs/design/96 section 6): wake finished snoozes, expire lapsed alerts, apply tier escalation, and
/// send the reminders that are due. Reminders and escalations are events that subscribers act on (GC lines, notifications). The pass
/// is idempotent: a second pass at the same time finds nothing due. The Jobs module (or an in-process timer without it) calls it.
/// </summary>
public sealed class AlertReminderSweep(
    AlertLifecycle lifecycle,
    IAlertStore store,
    AlertService service,
    Func<DateTimeOffset, bool>? inQuietWindow = null,
    TimeProvider? time = null,
    ILogger<AlertReminderSweep>? logger = null)
{
    public const int MaxPerPass = 1000;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Runs one pass and returns how many reminders were sent.</summary>
    public async ValueTask<int> RunAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var quiet = inQuietWindow?.Invoke(now) ?? false;
        var sent = 0;
        foreach (var alert in await store.ListLiveAsync(MaxPerPass, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                sent += await StepAsync(alert, now, quiet, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null) AlertLog.PassFailed(logger, ex, alert.AlertId);
            }
        }

        return sent;
    }

    private async ValueTask<int> StepAsync(AlertRecord alert, DateTimeOffset now, bool quiet, CancellationToken ct)
    {
        var current = alert;

        var woke = lifecycle.WakeFromSnooze(current, now);
        if (!ReferenceEquals(woke, current))
        {
            current = await service.SaveAndNotifyAsync(woke, "snooze_ended", AlertActorKind.System, "alerts", null, ct).ConfigureAwait(false);
        }

        var expired = lifecycle.Expire(current, now);
        if (!ReferenceEquals(expired, current))
        {
            await service.SaveAndNotifyAsync(expired, "expired", AlertActorKind.System, "alerts", null, ct).ConfigureAwait(false);
            return 0;
        }

        var raised = lifecycle.ApplyEscalation(current, now);
        if (!ReferenceEquals(raised, current))
        {
            current = await service.SaveAndNotifyAsync(raised, "escalated", AlertActorKind.System, "alerts", $"tier={raised.TierKey}", ct).ConfigureAwait(false);
        }

        if (!lifecycle.ReminderDue(current, now, quiet))
        {
            return 0;
        }

        await service.SaveAndNotifyAsync(lifecycle.MarkReminded(current, now), "reminder", AlertActorKind.System, "alerts", null, ct).ConfigureAwait(false);
        return 1;
    }
}
