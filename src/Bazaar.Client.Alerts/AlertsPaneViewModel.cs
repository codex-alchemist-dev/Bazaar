using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Alerts;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Alerts;

/// <summary>What the pane shows instead of, or above, the list.</summary>
public enum AlertsPaneState
{
    /// <summary>Nothing has been read yet.</summary>
    NotLoaded,

    /// <summary>The list is showing.</summary>
    Available,

    /// <summary>The server has no alerts module. The pane says so and offers nothing; the summary is null so no tile shows.</summary>
    ModuleAbsent,

    /// <summary>The server refused this principal.</summary>
    Forbidden,

    /// <summary>The server could not be reached.</summary>
    Unreachable,
}

/// <summary>Client-side knobs of the pane. The server's own caps (<c>alerts.snooze_max_hours</c>) still decide.</summary>
/// <param name="SnoozeChoices">The snooze lengths the pane offers, shortest first. Default one hour and four hours.</param>
public sealed record AlertsPaneOptions(IReadOnlyList<TimeSpan> SnoozeChoices)
{
    /// <summary>One hour and four hours.</summary>
    public static AlertsPaneOptions Default { get; } = new([TimeSpan.FromHours(1), TimeSpan.FromHours(4)]);
}

/// <summary>
/// The Alerts pane (docs/design/96 section 7, WP-A6): live alerts highest tier first, then oldest first, with acknowledge, snooze and
/// resolve. The server decides who may act and applies the life-cycle rules; this model only asks, and re-reads the list when the server
/// says no. Call on the UI thread.
/// </summary>
public sealed class AlertsPaneViewModel : IPaneViewModel
{
    private readonly IAlertFeed _feed;
    private readonly TimeProvider _time;
    private readonly AlertsPaneOptions _options;
    private List<AlertItem> _items = [];

    public AlertsPaneViewModel(IAlertFeed feed, TimeProvider? time = null, AlertsPaneOptions? options = null, string title = "Alerts")
    {
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        _time = time ?? TimeProvider.System;
        _options = options ?? AlertsPaneOptions.Default;
        Title = title;
    }

    public string Kind => PaneKinds.Alerts;

    public string Title { get; }

    /// <summary>Raised after the list, the state or the note changed.</summary>
    public event EventHandler? Changed;

    public AlertsPaneState State { get; private set; } = AlertsPaneState.NotLoaded;

    /// <summary>The live alerts, highest tier first, then oldest first.</summary>
    public IReadOnlyList<AlertItem> Items => _items;

    /// <summary>Open alerts by tier for the tile and the header. Null unless the list is showing, so a server without alerts gets no tile.</summary>
    public AlertSummary? Summary { get; private set; }

    /// <summary>The snooze lengths on offer.</summary>
    public IReadOnlyList<TimeSpan> SnoozeChoices => _options.SnoozeChoices;

    /// <summary>The result of the last action in words, or empty.</summary>
    public string Note { get; private set; } = string.Empty;

    /// <summary>The line above the list: the summary, or why there is no list.</summary>
    public string StatusText => State switch
    {
        AlertsPaneState.NotLoaded => "Loading alerts",
        AlertsPaneState.Available => Summary?.Line ?? "No open alerts",
        AlertsPaneState.ModuleAbsent => "This server has no alerts module.",
        AlertsPaneState.Forbidden => "Alerts are shown to the owner only.",
        _ => "Alerts could not be reached. Try again.",
    };

    /// <summary>Reads the live alerts. Never throws for a server problem.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await _feed.ListAsync(cancellationToken).ConfigureAwait(true);
        Apply(snapshot);
        Raise();
    }

    /// <summary>Acknowledges <paramref name="item"/>.</summary>
    public Task AcknowledgeAsync(AlertItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ActAsync(item, "acknowledge", _feed.AcknowledgeAsync(item.Id, cancellationToken), cancellationToken);
    }

    /// <summary>Snoozes <paramref name="item"/> for <paramref name="length"/> (the first choice when null).</summary>
    public Task SnoozeAsync(AlertItem item, TimeSpan? length = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var span = length ?? (_options.SnoozeChoices.Count > 0 ? _options.SnoozeChoices[0] : TimeSpan.FromHours(1));
        return ActAsync(item, "snooze", _feed.SnoozeAsync(item.Id, _time.GetUtcNow() + span, cancellationToken), cancellationToken);
    }

    /// <summary>Resolves <paramref name="item"/>.</summary>
    public Task ResolveAsync(AlertItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ActAsync(item, "resolve", _feed.ResolveAsync(item.Id, cancellationToken), cancellationToken);
    }

    private async Task ActAsync(AlertItem item, string verb, ValueTask<AlertActionResult> call, CancellationToken cancellationToken)
    {
        var result = await call.ConfigureAwait(true);
        switch (result.Outcome)
        {
            case AlertActionOutcome.Done when result.Alert is { } updated:
                Replace(item.Id, updated);
                Note = $"Done: {verb} {item.TierName.ToLowerInvariant()} alert.";
                Raise();
                return;
            case AlertActionOutcome.Forbidden:
                Note = $"You may not {verb} this alert.";
                break;
            case AlertActionOutcome.NotFound:
                Note = "That alert is gone.";
                break;
            case AlertActionOutcome.Refused:
                Note = verb == "snooze"
                    ? "The server refused the snooze. A top-tier alert must be acknowledged first, and a snooze has a cap."
                    : "The server refused: the alert is already closed.";
                break;
            default:
                Note = "The server could not be reached.";
                Raise();
                return;
        }

        // The server said no for a reason that may be stale on our side, so read the list again.
        var snapshot = await _feed.ListAsync(cancellationToken).ConfigureAwait(true);
        Apply(snapshot);
        Raise();
    }

    private void Replace(Guid id, AlertDto updated)
    {
        var next = _items.Where(i => i.Id != id).ToList();
        // A resolved alert comes back as closed and drops out; the server's live states are the three the pane shows.
        if (updated.State is "open" or "acknowledged" or "snoozed")
        {
            next.Add(AlertItem.From(updated));
        }

        SetItems(next);
    }

    private void Apply(AlertFeedSnapshot snapshot)
    {
        switch (snapshot.Status)
        {
            case AlertFeedStatus.Available:
                State = AlertsPaneState.Available;
                SetItems(snapshot.Alerts.Select(AlertItem.From).ToList());
                return;
            case AlertFeedStatus.ModuleAbsent:
                State = AlertsPaneState.ModuleAbsent;
                break;
            case AlertFeedStatus.Forbidden:
                State = AlertsPaneState.Forbidden;
                break;
            default:
                // A failed read keeps what is on screen; only the line above it changes.
                if (State == AlertsPaneState.NotLoaded)
                {
                    State = AlertsPaneState.Unreachable;
                }

                Note = "The server could not be reached.";
                return;
        }

        SetItems([]);
        Summary = null;
    }

    private void SetItems(List<AlertItem> items)
    {
        _items = items
            .OrderByDescending(i => i.TierRank)
            .ThenBy(i => i.OpenedAt)
            .ThenBy(i => i.Id)
            .ToList();
        Summary = AlertSummary.From(_items);
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
