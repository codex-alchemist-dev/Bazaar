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
    ILogger<AlertReminderSweep>? logger = null,
    IEnumerable<IAlertReminderSink>? sinks = null,
    AlertTierRegistry? tiers = null)
{
    public const int MaxPerPass = 1000;

    /// <summary>Single lines one target gets per pass before the rest fold into a summary (normal tiers, top tier).</summary>
    public const int NormalBudget = 3;
    public const int TopBudget = 8;

    /// <summary>The producer's own GC id in <see cref="AlertRecord.PayloadIds"/>.</summary>
    public const string GcPayloadKey = "gc";

    private readonly IAlertReminderSink[] _sinks = sinks?.ToArray() ?? [];

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Runs one pass and returns how many reminders were sent.</summary>
    public async ValueTask<int> RunAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var quiet = inQuietWindow?.Invoke(now) ?? false;
        var sent = 0;
        var reminded = new List<(AlertRecord Alert, string Target)>();
        foreach (var alert in await store.ListLiveAsync(MaxPerPass, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await StepAsync(alert, now, quiet, ct).ConfigureAwait(false) is { } r)
                {
                    sent++;
                    reminded.Add((r, r.PayloadIds.GetValueOrDefault(GcPayloadKey) ?? string.Empty));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null) AlertLog.PassFailed(logger, ex, alert.AlertId);
            }
        }

        await DeliverAsync(reminded, ct).ConfigureAwait(false);
        return sent;
    }

    private async ValueTask DeliverAsync(List<(AlertRecord Alert, string Target)> reminded, CancellationToken ct)
    {
        if (reminded.Count == 0 || _sinks.Length == 0)
        {
            return;
        }

        var byId = reminded.ToDictionary(r => r.Alert.AlertId, r => r.Alert);
        foreach (var line in AlertReminderFolder.Fold(reminded, NormalBudget, TopBudget, tiers ?? lifecycle.Tiers))
        {
            var alerts = line.AlertIds.Select(id => byId[id]).ToList();
            foreach (var sink in _sinks)
            {
                try
                {
                    await sink.DeliverAsync(line, alerts, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (logger is not null) AlertLog.SinkFailed(logger, ex, line.Target);
                }
            }
        }
    }

    private async ValueTask<AlertRecord?> StepAsync(AlertRecord alert, DateTimeOffset now, bool quiet, CancellationToken ct)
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
            return null;
        }

        var raised = lifecycle.ApplyEscalation(current, now);
        if (!ReferenceEquals(raised, current))
        {
            current = await service.SaveAndNotifyAsync(raised, "escalated", AlertActorKind.System, "alerts", $"tier={raised.TierKey}", ct).ConfigureAwait(false);
        }

        if (!lifecycle.ReminderDue(current, now, quiet))
        {
            return null;
        }

        return await service.SaveAndNotifyAsync(lifecycle.MarkReminded(current, now), "reminder", AlertActorKind.System, "alerts", null, ct).ConfigureAwait(false);
    }
}
