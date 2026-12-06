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
    AlertTierRegistry? tiers = null,
    IAlertSettingsRefresher? settings = null,
    AlertRuntimeSettings? runtime = null)
{
    public const int MaxPerPass = 1000;

    /// <summary>Single lines one target gets per pass before the rest fold into a summary (normal tiers, top tier).</summary>
    public const int NormalBudget = 3;
    public const int TopBudget = 8;

    /// <summary>The producer's own GC id in <see cref="AlertRecord.PayloadIds"/>.</summary>
    public const string GcPayloadKey = "gc";

    private readonly IAlertReminderSink[] _sinks = sinks?.ToArray() ?? [];

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    // Lines sent per target in the last hour, for the hourly cap. In memory: a restart starts the count again.
    private readonly Dictionary<string, List<DateTimeOffset>> _sent = new(StringComparer.Ordinal);

    private int SentInLastHour(string target, DateTimeOffset now)
    {
        if (!_sent.TryGetValue(target, out var times))
        {
            return 0;
        }

        times.RemoveAll(t => now - t >= TimeSpan.FromHours(1));
        return times.Count;
    }

    /// <summary>Runs one pass and returns how many reminders were sent.</summary>
    public async ValueTask<int> RunAsync(CancellationToken ct = default)
    {
        // Settings first, so a policy or tier change applies to this pass.
        if (settings is not null)
        {
            await settings.RefreshAsync(ct).ConfigureAwait(false);
        }

        var now = _time.GetUtcNow();
        var quiet = inQuietWindow?.Invoke(now) ?? runtime?.QuietWindow?.Contains(now) ?? false;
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
        var cap = Math.Max(1, runtime?.RemindersPerHourPerRecipient ?? 12);
        var now = _time.GetUtcNow();
        var registry = tiers ?? lifecycle.Tiers;
        var lines = new List<AlertReminderLine>();
        foreach (var group in reminded.GroupBy(r => r.Target, StringComparer.Ordinal))
        {
            // Per target and hour: single lines while under the cap, then one summary. The top tier has twice the budget (doc 96 section 6).
            var sentBefore = SentInLastHour(group.Key, now);
            var folded = AlertReminderFolder.Fold(group, Math.Min(NormalBudget, Math.Max(0, cap - sentBefore)), Math.Min(TopBudget, Math.Max(0, cap * 2 - sentBefore)), registry);
            lines.AddRange(folded);
            if (!_sent.TryGetValue(group.Key, out var times)) { _sent[group.Key] = times = []; }
            times.AddRange(folded.Select(_ => now));
        }

        foreach (var line in lines)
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
