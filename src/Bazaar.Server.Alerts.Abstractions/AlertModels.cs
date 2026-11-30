namespace Bazaar.Server.Alerts;

/// <summary>
/// One alert tier (docs/design/96 section 4). A tier is a row, not an enum, so the operator can rename, add or remove tiers.
/// Tiers are written by name (green, yellow, red) and never by number, to stay apart from the numbered approval tiers of doc 15.
/// </summary>
/// <param name="Key">Stable token such as <c>green</c>.</param>
/// <param name="Rank">Higher is more urgent. Unique across the registry.</param>
/// <param name="DisplayName">Name shown to people.</param>
/// <param name="ThemeToken">Theme brush key, for example <c>Bazaar.brush.alert.red</c>.</param>
public sealed record AlertTier(string Key, int Rank, string DisplayName, string ThemeToken);

/// <summary>Life-cycle state of an alert (doc 96 section 5).</summary>
public enum AlertState
{
    Open,
    Acknowledged,
    Snoozed,
    Resolved,
    Expired,
}

/// <summary>Trust mark carried from the producer (doc 15). The module carries it and never clears it.</summary>
public enum AlertSourceTrust
{
    Clean,
    Soft,
    Hard,
}

/// <summary>Who acts on an alert.</summary>
public enum AlertActorKind
{
    Owner,
    Human,
    Agent,
    System,
}

/// <summary>The principal acknowledging, snoozing or resolving an alert. An agent's action never counts as human approval.</summary>
/// <param name="Kind">Owner, human, agent or system.</param>
/// <param name="Id">Principal id, recorded in the alert event.</param>
/// <param name="Roles">Roles held by a human principal.</param>
public sealed record AlertActor(AlertActorKind Kind, string Id, IReadOnlySet<string> Roles)
{
    public static AlertActor Owner(string id) => new(AlertActorKind.Owner, id, new HashSet<string>());
}

/// <summary>What a producer publishes. Identifiers only, never content (doc 96 section 5).</summary>
/// <param name="Producer">Producer module id.</param>
/// <param name="Kind">Open kind token such as <c>council.escalation</c>.</param>
/// <param name="Fingerprint">Dedupe key: producer, kind and subject.</param>
/// <param name="TierKey">Tier key, already mapped from the producer's own severity words.</param>
/// <param name="SubjectRef">Pointer to the producer's own record.</param>
/// <param name="PayloadIds">Identifiers only.</param>
/// <param name="SourceTrust">The producer's taint mark.</param>
/// <param name="OwningRole">Role that may act on the alert. Default <c>owner</c>.</param>
/// <param name="SubjectOwnerId">Agent or person who owns the subject, if any.</param>
/// <param name="ExpiresAt">Optional lifetime end.</param>
public sealed record AlertPublication(
    string Producer,
    string Kind,
    string Fingerprint,
    string TierKey,
    string SubjectRef,
    IReadOnlyDictionary<string, string> PayloadIds,
    AlertSourceTrust SourceTrust = AlertSourceTrust.Clean,
    string OwningRole = "owner",
    string? SubjectOwnerId = null,
    DateTimeOffset? ExpiresAt = null);

/// <summary>The stored alert (doc 96 section 5).</summary>
public sealed record AlertRecord(
    Guid AlertId,
    string Producer,
    string Kind,
    string Fingerprint,
    string TierKey,
    AlertState State,
    string SubjectRef,
    IReadOnlyDictionary<string, string> PayloadIds,
    AlertSourceTrust SourceTrust,
    string OwningRole,
    string? SubjectOwnerId,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ExpiresAt,
    string? AckBy,
    DateTimeOffset? AckAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset? SnoozedUntil,
    DateTimeOffset? NextReminderAt,
    int ReminderCount,
    DateTimeOffset LastRaisedAt);

/// <summary>One append-only row of an alert's history.</summary>
public sealed record AlertEvent(Guid AlertId, string Kind, AlertActorKind ActorKind, string ActorId, DateTimeOffset At, string? Detail);

/// <summary>Reminder policy for one tier (doc 96 section 6). Zero or null means off.</summary>
/// <param name="OpenInterval">Interval between reminders while Open. Null for none.</param>
/// <param name="OpenMax">Reminders while Open at the fast interval. After that <see cref="OpenSlowInterval"/> applies.</param>
/// <param name="OpenSlowInterval">Interval after <see cref="OpenMax"/>. Null stops reminders.</param>
/// <param name="AcknowledgedInterval">Interval while Acknowledged. Null for none.</param>
/// <param name="AcknowledgedMax">Cap while Acknowledged. Zero is unlimited only when an interval is set and the cap is null.</param>
/// <param name="EscalateAfter">Raise to <see cref="EscalateToTierKey"/> after this long unacknowledged. Null is off.</param>
/// <param name="EscalateToTierKey">Target tier of a raise.</param>
/// <param name="QuietApplies">Whether the quiet window holds this tier back. Ignored (forced false) for the top tier.</param>
/// <param name="Channels">Delivery channel ids for this tier (doc 96 section 11, <c>alerts.policy.&lt;tier&gt;.channels</c>): the reserved tokens <c>in_client</c> and <c>gc</c>, and doc 94 registry channel ids. Null means every channel.</param>
/// <param name="ChainEscalateAfter">How long an unacknowledged alert waits before the owner escalation chain steps up (<c>alerts.policy.&lt;tier&gt;.escalation_min</c>). Null is off. Carried for the chain; the reminder sweep does not read it.</param>
public sealed record AlertTierPolicy(
    TimeSpan? OpenInterval,
    int OpenMax,
    TimeSpan? OpenSlowInterval,
    TimeSpan? AcknowledgedInterval,
    int? AcknowledgedMax,
    TimeSpan? EscalateAfter,
    string? EscalateToTierKey,
    bool QuietApplies,
    IReadOnlyList<string>? Channels = null,
    TimeSpan? ChainEscalateAfter = null);

/// <summary>
/// Where the reminder policy comes from (doc 96 sections 6 and 11): one policy per tier, and the recipients of the notification
/// channels. The Alerts module implements it over the settings store; a consumer reads the latest snapshot and never blocks.
/// </summary>
public interface IAlertPolicyProvider
{
    /// <summary>The policy of a tier. A tier key the provider does not know gets the shipped default for its rank.</summary>
    AlertTierPolicy PolicyFor(string tierKey);

    /// <summary>Recipient tokens an operator configured for a registry channel id (an address, a device token). Empty when none.</summary>
    IReadOnlyList<string> RecipientsFor(string channelId);
}

/// <summary>Result of a publish.</summary>
public sealed record AlertPublishResult(AlertRecord Alert, bool Created, bool TierRaised);

/// <summary>Producers publish through this seam. When the module is absent the seam is a no-op and the producer's own path keeps working.</summary>
public interface IAlertPublisher
{
    ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default);

    ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default);
}

/// <summary>Consumers (GC reminders, notifications, dashboards, Kodo, Status) subscribe to alert changes.</summary>
public interface IAlertSubscriber
{
    ValueTask OnAlertChangedAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default);
}

/// <summary>Provider seam for the alert store (the Postgres provider implements it). Writes are idempotent by fingerprint.</summary>
public interface IAlertStore
{
    ValueTask<AlertRecord?> FindOpenByFingerprintAsync(string fingerprint, CancellationToken ct = default);

    ValueTask<AlertRecord?> GetAsync(Guid alertId, CancellationToken ct = default);

    /// <summary>Saves the alert and appends the event in one transaction. Throws <see cref="AlertConflictException"/> when another open alert already holds the fingerprint.</summary>
    ValueTask SaveAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default);

    /// <summary>Every alert that is not Resolved or Expired, oldest first, at most <paramref name="limit"/>.</summary>
    ValueTask<IReadOnlyList<AlertRecord>> ListLiveAsync(int limit, CancellationToken ct = default);

    /// <summary>The append-only history of one alert, oldest first.</summary>
    ValueTask<IReadOnlyList<AlertEvent>> ListEventsAsync(Guid alertId, CancellationToken ct = default);
}

/// <summary>
/// Receives the reminders due in one sweep, already folded per target (doc 96 sections 6 and 7). A GC sink posts one line per GC; a
/// notification sink sends one summary per recipient. <see cref="AlertReminderLine.Target"/> is the producer's <c>gc</c> id or empty.
/// </summary>
public interface IAlertReminderSink
{
    ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default);
}

/// <summary>One line to post: a single alert, or a fold of several alerts reminded for the same target in one pass.</summary>
public sealed record AlertReminderLine(string Target, IReadOnlyList<Guid> AlertIds, IReadOnlyDictionary<string, int> CountByTier, bool IsSummary);

/// <summary>Acknowledge, snooze and resolve by a person (doc 96 section 5). Rules are the life cycle's; this seam adds storage and fan-out.</summary>
public interface IAlertActions
{
    ValueTask<AlertRecord> AcknowledgeAsync(Guid alertId, AlertActor actor, CancellationToken ct = default);

    ValueTask<AlertRecord> SnoozeAsync(Guid alertId, AlertActor actor, DateTimeOffset until, CancellationToken ct = default);

    ValueTask<AlertRecord> ResolveAsync(Guid alertId, AlertActor actor, CancellationToken ct = default);
}

/// <summary>Raised by a store when a second live alert would take an open fingerprint. The caller re-reads and folds.</summary>
public sealed class AlertConflictException(string fingerprint) : InvalidOperationException($"An open alert already holds fingerprint '{fingerprint}'.")
{
    public string Fingerprint { get; } = fingerprint;
}

/// <summary>Raised when a rule of the alert life cycle is broken.</summary>
public sealed class AlertRuleException(string message) : InvalidOperationException(message);
