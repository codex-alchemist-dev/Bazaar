using Bazaar.Contracts.Alerts;

namespace Bazaar.Client.Alerts;

/// <summary>Whether the server has an alerts module the client may read (docs/design/96 section 9).</summary>
public enum AlertFeedStatus
{
    /// <summary>The list came back.</summary>
    Available,

    /// <summary>The server has no alerts module (404) or its store is not composed (503). The pane and tile are left out.</summary>
    ModuleAbsent,

    /// <summary>The server refused this principal (401 or 403). Alerts are owner-only for now.</summary>
    Forbidden,

    /// <summary>The server could not be reached or answered something unexpected.</summary>
    Unreachable,
}

/// <summary>One read of the live alerts.</summary>
/// <param name="Status">What the read found.</param>
/// <param name="Alerts">The live alerts, in the server's order. Empty unless <paramref name="Status"/> is <see cref="AlertFeedStatus.Available"/>.</param>
public sealed record AlertFeedSnapshot(AlertFeedStatus Status, IReadOnlyList<AlertDto> Alerts)
{
    /// <summary>A snapshot with no alerts and the given status.</summary>
    public static AlertFeedSnapshot Of(AlertFeedStatus status) => new(status, []);
}

/// <summary>What the server did with an acknowledge, snooze or resolve.</summary>
public enum AlertActionOutcome
{
    /// <summary>Done. The updated alert came back.</summary>
    Done,

    /// <summary>The caller may not act on this alert (403).</summary>
    Forbidden,

    /// <summary>No such alert any more (404).</summary>
    NotFound,

    /// <summary>A life-cycle rule refused it (409): already closed, a snooze outside the cap, or a top-tier alert not yet acknowledged.</summary>
    Refused,

    /// <summary>The server could not be reached or has no alerts module.</summary>
    Unavailable,
}

/// <summary>The result of one action.</summary>
/// <param name="Outcome">What the server did.</param>
/// <param name="Alert">The updated alert when <paramref name="Outcome"/> is <see cref="AlertActionOutcome.Done"/>.</param>
public sealed record AlertActionResult(AlertActionOutcome Outcome, AlertDto? Alert = null);

/// <summary>The client's seam to the alert routes. The HTTP implementation is <see cref="HttpAlertFeed"/>; a head or a test may supply another.</summary>
public interface IAlertFeed
{
    /// <summary>Reads the live alerts. Never throws for a server problem; the status says what happened.</summary>
    ValueTask<AlertFeedSnapshot> ListAsync(CancellationToken cancellationToken);

    /// <summary>Acknowledges one alert.</summary>
    ValueTask<AlertActionResult> AcknowledgeAsync(Guid alertId, CancellationToken cancellationToken);

    /// <summary>Snoozes one alert until <paramref name="until"/>.</summary>
    ValueTask<AlertActionResult> SnoozeAsync(Guid alertId, DateTimeOffset until, CancellationToken cancellationToken);

    /// <summary>Resolves one alert.</summary>
    ValueTask<AlertActionResult> ResolveAsync(Guid alertId, CancellationToken cancellationToken);
}
