namespace Bazaar.Server.Alerts;

/// <summary>
/// The alert life cycle as pure functions of (record, input, time) (docs/design/96 sections 4 to 6). No I/O, no clock of its own.
/// A tier is raised, never silently lowered; the top tier is never snoozed unacknowledged, never expired by silence and never quieted.
/// </summary>
public sealed class AlertLifecycle(AlertTierRegistry tiers, Func<string, AlertTierPolicy> policyFor, TimeSpan snoozeMax, AlertRuntimeSettings? runtime = null)
{
    public AlertTierRegistry Tiers { get; } = tiers;

    /// <summary>Opens an alert, or folds a repeat of an open fingerprint into it and raises its tier when the new tier is higher.</summary>
    public AlertPublishResult Publish(AlertRecord? existingOpen, AlertPublication p, Guid newId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(p);
        var tier = Tiers.Get(p.TierKey);
        if (existingOpen is null || existingOpen.State is AlertState.Resolved or AlertState.Expired)
        {
            var fresh = new AlertRecord(newId, p.Producer, p.Kind, p.Fingerprint, tier.Key, AlertState.Open, p.SubjectRef, p.PayloadIds,
                p.SourceTrust, p.OwningRole, p.SubjectOwnerId, now, p.ExpiresAt, null, null, null, null, null, 0, now);
            return new AlertPublishResult(fresh with { NextReminderAt = NextReminder(fresh, now) }, true, false);
        }

        var current = Tiers.Get(existingOpen.TierKey);
        var raised = tier.Rank > current.Rank;
        var next = existingOpen with
        {
            TierKey = raised ? tier.Key : existingOpen.TierKey,
            PayloadIds = p.PayloadIds,
            SourceTrust = Max(existingOpen.SourceTrust, p.SourceTrust),
            ExpiresAt = p.ExpiresAt ?? existingOpen.ExpiresAt,
            LastRaisedAt = raised ? now : existingOpen.LastRaisedAt,
        };

        if (raised)
        {
            // A higher tier re-opens an acknowledged or snoozed alert (doc 96 section 5) and restarts its reminders.
            next = next with { State = AlertState.Open, AckBy = null, AckAt = null, SnoozedUntil = null, ReminderCount = 0 };
            next = next with { NextReminderAt = NextReminder(next, now) };
        }

        return new AlertPublishResult(next, false, raised);
    }

    public AlertRecord Acknowledge(AlertRecord a, AlertActor actor, DateTimeOffset now)
    {
        RequireLive(a);
        RequireMayAct(a, actor);
        return a with
        {
            State = AlertState.Acknowledged,
            AckBy = actor.Id,
            AckAt = now,
            SnoozedUntil = null,
            ReminderCount = 0,
            NextReminderAt = NextReminder(a with { State = AlertState.Acknowledged, ReminderCount = 0 }, now),
        };
    }

    public AlertRecord Snooze(AlertRecord a, AlertActor actor, DateTimeOffset until, DateTimeOffset now)
    {
        RequireLive(a);
        RequireMayAct(a, actor);
        if (Tiers.IsTop(a.TierKey) && a.State != AlertState.Acknowledged)
        {
            throw new AlertRuleException("The top tier can be snoozed only after it is acknowledged.");
        }

        if (until <= now || until - now > (runtime?.SnoozeMax ?? snoozeMax))
        {
            throw new AlertRuleException("Snooze must end in the future and within the snooze cap.");
        }

        return a with { State = AlertState.Snoozed, SnoozedUntil = until, NextReminderAt = until };
    }

    /// <summary>Called when a snooze time passes. Returns the alert Open again with its reminders restarted.</summary>
    public AlertRecord WakeFromSnooze(AlertRecord a, DateTimeOffset now) =>
        a.State == AlertState.Snoozed && a.SnoozedUntil is { } until && now >= until
            ? a with { State = AlertState.Open, SnoozedUntil = null, ReminderCount = 0, NextReminderAt = NextReminder(a with { State = AlertState.Open, ReminderCount = 0 }, now) }
            : a;

    /// <summary>The producer says the condition is gone.</summary>
    public static AlertRecord ResolveByProducer(AlertRecord a, DateTimeOffset now) => Resolve(a, now);

    /// <summary>A person resolves. Agents may resolve only green and yellow alerts they own; the top tier needs the owner or the owning role.</summary>
    public AlertRecord ResolveByActor(AlertRecord a, AlertActor actor, DateTimeOffset now)
    {
        RequireLive(a);
        RequireMayAct(a, actor);
        return Resolve(a, now);
    }

    /// <summary>Expires a live alert whose declared lifetime has passed. The top tier is never expired by silence.</summary>
    public AlertRecord Expire(AlertRecord a, DateTimeOffset now) =>
        a.State is AlertState.Resolved or AlertState.Expired || a.ExpiresAt is not { } at || now < at || Tiers.IsTop(a.TierKey)
            ? a
            : a with { State = AlertState.Expired, ResolvedAt = now, NextReminderAt = null };

    /// <summary>Raises an unacknowledged alert when its policy says so (for example yellow to red after a set time).</summary>
    public AlertRecord ApplyEscalation(AlertRecord a, DateTimeOffset now)
    {
        var policy = policyFor(a.TierKey);
        if (a.State != AlertState.Open || policy.EscalateAfter is not { } after || policy.EscalateToTierKey is not { } toKey
            || now - a.LastRaisedAt < after || !Tiers.TryGet(toKey, out var to) || to.Rank <= Tiers.Get(a.TierKey).Rank)
        {
            return a;
        }

        var raised = a with { TierKey = to.Key, LastRaisedAt = now, ReminderCount = 0 };
        return raised with { NextReminderAt = NextReminder(raised, now) };
    }

    /// <summary>When the next reminder is due after <paramref name="from"/>, or null when the policy has none left.</summary>
    public DateTimeOffset? NextReminder(AlertRecord a, DateTimeOffset from)
    {
        var p = policyFor(a.TierKey);
        switch (a.State)
        {
            case AlertState.Open:
                if (p.OpenInterval is not { } fast)
                {
                    return null;
                }

                if (a.ReminderCount < p.OpenMax)
                {
                    return from + fast;
                }

                return p.OpenSlowInterval is { } slow ? from + slow : null;
            case AlertState.Acknowledged:
                if (p.AcknowledgedInterval is not { } ackInterval || (p.AcknowledgedMax is { } cap && a.ReminderCount >= cap))
                {
                    return null;
                }

                return from + ackInterval;
            case AlertState.Snoozed:
                return a.SnoozedUntil;
            default:
                return null;
        }
    }

    /// <summary>True when a reminder is due. The quiet window never holds back the top tier.</summary>
    public bool ReminderDue(AlertRecord a, DateTimeOffset now, bool inQuietWindow) =>
        a.State is AlertState.Open or AlertState.Acknowledged
        && a.NextReminderAt is { } at && now >= at
        && !(inQuietWindow && policyFor(a.TierKey).QuietApplies && !Tiers.IsTop(a.TierKey));

    /// <summary>Records a sent reminder and schedules the next one.</summary>
    public AlertRecord MarkReminded(AlertRecord a, DateTimeOffset now)
    {
        var counted = a with { ReminderCount = a.ReminderCount + 1 };
        return counted with { NextReminderAt = NextReminder(counted, now) };
    }

    /// <summary>
    /// Whether an actor may acknowledge, snooze or resolve (doc 96 section 5). The owner may always. A human may when they hold the owning role.
    /// An agent may act only on a green or yellow (non-top) alert it owns that is not hard-tainted. System actors may not acknowledge.
    /// </summary>
    public bool MayAct(AlertRecord a, AlertActor actor) => actor.Kind switch
    {
        AlertActorKind.Owner => true,
        AlertActorKind.Human => actor.Roles.Contains(a.OwningRole),
        AlertActorKind.Agent => !Tiers.IsTop(a.TierKey)
            && a.SourceTrust != AlertSourceTrust.Hard
            && a.SubjectOwnerId is { } owner
            && string.Equals(owner, actor.Id, StringComparison.Ordinal),
        _ => false,
    };

    private void RequireMayAct(AlertRecord a, AlertActor actor)
    {
        if (!MayAct(a, actor))
        {
            throw new AlertRuleException("This principal may not act on this alert.");
        }
    }

    private static void RequireLive(AlertRecord a)
    {
        if (a.State is AlertState.Resolved or AlertState.Expired)
        {
            throw new AlertRuleException("The alert is already closed.");
        }
    }

    private static AlertRecord Resolve(AlertRecord a, DateTimeOffset now) =>
        a.State is AlertState.Resolved or AlertState.Expired ? a : a with { State = AlertState.Resolved, ResolvedAt = now, NextReminderAt = null, SnoozedUntil = null };

    private static AlertSourceTrust Max(AlertSourceTrust x, AlertSourceTrust y) => (AlertSourceTrust)Math.Max((int)x, (int)y);
}
