namespace Bazaar.Contracts.Alerts;

/// <summary>The alert routes the client and the server share (docs/design/96 section 7, WP-A6). Paths are relative to the server base address.</summary>
public static class AlertRoutes
{
    /// <summary><c>GET</c>: the live alerts (not Resolved, not Expired), as an <see cref="AlertDto"/> array.</summary>
    public const string List = "alerts";

    /// <summary><c>POST</c> template: acknowledge the alert with the id in the path. Answers the updated <see cref="AlertDto"/>.</summary>
    public const string AcknowledgeTemplate = "alerts/{id:guid}/acknowledge";

    /// <summary><c>POST</c> template: snooze the alert with the id in the path, body <see cref="AlertSnoozeDto"/>. Answers the updated <see cref="AlertDto"/>.</summary>
    public const string SnoozeTemplate = "alerts/{id:guid}/snooze";

    /// <summary><c>POST</c> template: resolve the alert with the id in the path. Answers the updated <see cref="AlertDto"/>.</summary>
    public const string ResolveTemplate = "alerts/{id:guid}/resolve";

    /// <summary>The acknowledge path for one alert.</summary>
    public static string Acknowledge(Guid alertId) => $"alerts/{alertId:D}/acknowledge";

    /// <summary>The snooze path for one alert.</summary>
    public static string Snooze(Guid alertId) => $"alerts/{alertId:D}/snooze";

    /// <summary>The resolve path for one alert.</summary>
    public static string Resolve(Guid alertId) => $"alerts/{alertId:D}/resolve";
}

/// <summary>
/// One live alert as the client sees it. Content-free (doc 96 section 10): identifiers and tokens only, never text. The client builds the
/// display line from <see cref="Kind"/> and <see cref="PayloadIds"/>. The tier's name, rank and theme token travel with the alert because
/// the operator may rename, add or remove tiers.
/// </summary>
/// <param name="Id">Alert id.</param>
/// <param name="Producer">Producer module id.</param>
/// <param name="Kind">Kind token such as <c>council.escalation</c>.</param>
/// <param name="TierKey">Tier key such as <c>red</c>.</param>
/// <param name="TierName">Display name of the tier.</param>
/// <param name="TierRank">Rank of the tier; higher is more urgent.</param>
/// <param name="ThemeToken">Theme brush key of the tier, for example <c>Bazaar.brush.alert.red</c>.</param>
/// <param name="State">One of <c>open</c>, <c>acknowledged</c>, <c>snoozed</c>.</param>
/// <param name="SubjectRef">Pointer to the producer's own record.</param>
/// <param name="PayloadIds">Identifiers only.</param>
/// <param name="SourceTrust">One of <c>clean</c>, <c>soft</c>, <c>hard</c>.</param>
/// <param name="OpenedAt">When the alert opened.</param>
/// <param name="SnoozedUntil">End of the snooze, when snoozed.</param>
/// <param name="ReminderCount">Reminders sent so far.</param>
/// <param name="CanAct">Whether the caller may acknowledge, snooze or resolve it. The server decides; the client only hides the controls.</param>
public sealed record AlertDto(
    Guid Id,
    string Producer,
    string Kind,
    string TierKey,
    string TierName,
    int TierRank,
    string ThemeToken,
    string State,
    string SubjectRef,
    IReadOnlyDictionary<string, string> PayloadIds,
    string SourceTrust,
    DateTimeOffset OpenedAt,
    DateTimeOffset? SnoozedUntil,
    int ReminderCount,
    bool CanAct);

/// <summary>Body of a snooze: when it ends. The server refuses a time in the past or beyond <c>alerts.snooze_max_hours</c>.</summary>
/// <param name="Until">End of the snooze.</param>
public sealed record AlertSnoozeDto(DateTimeOffset Until);
