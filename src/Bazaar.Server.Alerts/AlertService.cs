using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Alerts;

/// <summary>
/// Publishes and acts on alerts (docs/design/96 sections 5 and 10): the life cycle's rules, the store, and fan-out to subscribers
/// (audit, GC lines, notifications, dashboards). Holds no state of its own beyond a per-producer publish counter. A subscriber that
/// throws is logged and skipped; it never fails a publish or hides an alert from the others.
/// </summary>
public sealed class AlertService(
    AlertLifecycle lifecycle,
    IAlertStore store,
    IEnumerable<IAlertSubscriber> subscribers,
    TimeProvider? time = null,
    ILogger<AlertService>? logger = null,
    int publishPerMinute = 60,
    AlertRuntimeSettings? runtime = null) : IAlertPublisher, IAlertActions
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly IAlertSubscriber[] _subscribers = subscribers.ToArray();
    private readonly Dictionary<string, (long Minute, int Count)> _window = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private long _overflow;

    private int Cap => runtime?.PublishPerMinute ?? publishPerMinute;

    /// <summary>Publications refused by the per-producer rate cap since start. The pane shows it, so overflow is never silent.</summary>
    public long OverflowCount => Interlocked.Read(ref _overflow);

    public async ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(publication);
        if (!TryTake(publication.Producer))
        {
            Interlocked.Increment(ref _overflow);
            if (logger is not null) AlertLog.PublishRefused(logger, publication.Producer, Cap);
            return null;
        }

        for (var attempt = 0; ; attempt++)
        {
            var now = _time.GetUtcNow();
            var existing = await store.FindOpenByFingerprintAsync(publication.Fingerprint, ct).ConfigureAwait(false);
            var result = lifecycle.Publish(existing, publication, Guid.NewGuid(), now);
            if (existing is not null && !result.Created && !result.TierRaised && Unchanged(existing, result.Alert))
            {
                return result; // a repeat that changes nothing writes nothing, so a polling producer cannot grow the history
            }

            var kind = result.Created ? "opened" : result.TierRaised ? "raised" : "refreshed";
            var change = new AlertEvent(result.Alert.AlertId, kind, AlertActorKind.System, publication.Producer, now, $"tier={result.Alert.TierKey}");
            try
            {
                await store.SaveAsync(result.Alert, change, ct).ConfigureAwait(false);
            }
            catch (AlertConflictException) when (attempt == 0)
            {
                continue; // another writer took the fingerprint between the read and the write; fold into theirs
            }

            if (kind != "refreshed")
            {
                await FanOutAsync(result.Alert, change, ct).ConfigureAwait(false);
            }

            return result;
        }
    }

    public async ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default)
    {
        var open = await store.FindOpenByFingerprintAsync(fingerprint, ct).ConfigureAwait(false);
        if (open is null || !string.Equals(open.Producer, producer, StringComparison.Ordinal))
        {
            return;
        }

        await SaveAndNotifyAsync(AlertLifecycle.ResolveByProducer(open, _time.GetUtcNow()), "resolved", AlertActorKind.System, producer, null, ct).ConfigureAwait(false);
    }

    public async ValueTask<AlertRecord> AcknowledgeAsync(Guid alertId, AlertActor actor, CancellationToken ct = default)
    {
        var a = await GetAsync(alertId, ct).ConfigureAwait(false);
        return await SaveAndNotifyAsync(lifecycle.Acknowledge(a, actor, _time.GetUtcNow()), "acknowledged", actor.Kind, actor.Id, null, ct).ConfigureAwait(false);
    }

    public async ValueTask<AlertRecord> SnoozeAsync(Guid alertId, AlertActor actor, DateTimeOffset until, CancellationToken ct = default)
    {
        var a = await GetAsync(alertId, ct).ConfigureAwait(false);
        return await SaveAndNotifyAsync(lifecycle.Snooze(a, actor, until, _time.GetUtcNow()), "snoozed", actor.Kind, actor.Id, $"until={until:O}", ct).ConfigureAwait(false);
    }

    async ValueTask<AlertRecord> IAlertActions.ResolveAsync(Guid alertId, AlertActor actor, CancellationToken ct)
    {
        var a = await GetAsync(alertId, ct).ConfigureAwait(false);
        return await SaveAndNotifyAsync(lifecycle.ResolveByActor(a, actor, _time.GetUtcNow()), "resolved", actor.Kind, actor.Id, null, ct).ConfigureAwait(false);
    }

    internal async ValueTask<AlertRecord> SaveAndNotifyAsync(AlertRecord next, string kind, AlertActorKind actorKind, string actorId, string? detail, CancellationToken ct)
    {
        var change = new AlertEvent(next.AlertId, kind, actorKind, actorId, _time.GetUtcNow(), detail);
        await store.SaveAsync(next, change, ct).ConfigureAwait(false);
        await FanOutAsync(next, change, ct).ConfigureAwait(false);
        return next;
    }

    private static bool Unchanged(AlertRecord before, AlertRecord after) =>
        before.PayloadIds.Count == after.PayloadIds.Count
        && before.PayloadIds.All(p => after.PayloadIds.TryGetValue(p.Key, out var v) && string.Equals(v, p.Value, StringComparison.Ordinal))
        && before.ExpiresAt == after.ExpiresAt
        && before.SourceTrust == after.SourceTrust;

    private async ValueTask<AlertRecord> GetAsync(Guid id, CancellationToken ct) =>
        await store.GetAsync(id, ct).ConfigureAwait(false) ?? throw new AlertRuleException("No such alert.");

    private async ValueTask FanOutAsync(AlertRecord alert, AlertEvent change, CancellationToken ct)
    {
        foreach (var s in _subscribers)
        {
            try
            {
                await s.OnAlertChangedAsync(alert, change, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null) AlertLog.SubscriberFailed(logger, ex, change.Kind, alert.AlertId);
            }
        }
    }

    private bool TryTake(string producer)
    {
        var minute = _time.GetUtcNow().ToUnixTimeSeconds() / 60;
        lock (_gate)
        {
            var (m, c) = _window.GetValueOrDefault(producer);
            c = m == minute ? c + 1 : 1;
            _window[producer] = (minute, c);
            return c <= Cap;
        }
    }
}
