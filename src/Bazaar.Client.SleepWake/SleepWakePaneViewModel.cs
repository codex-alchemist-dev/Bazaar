using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.SleepWake;

/// <summary>What the sub-view shows instead of, or above, its rows.</summary>
public enum SleepWakePaneState
{
    NotLoaded,
    Available,
    NotConnected,
    ModuleAbsent,
    Denied,
    Unreachable,
}

/// <summary>
/// The Sleep-wake Monitor sub-view (docs/design/75 WP15): which services sleep, which are asleep, waking or failed, their policy, the next
/// scheduled wake and the wakes in the last hour. Force wake and sleep now are offered only where the server said the viewer may and the
/// state allows them, and each needs a reason because the server audits it. A refusal is shown with the guard's reason. Call on the UI thread.
/// </summary>
public sealed class SleepWakePaneViewModel : IPaneViewModel
{
    private readonly ISleepWakeFeed? _feed;

    public SleepWakePaneViewModel(ISleepWakeFeed? feed, string? title = null)
    {
        _feed = feed;
        Title = title ?? "Sleep and wake";
        State = feed is null ? SleepWakePaneState.NotConnected : SleepWakePaneState.NotLoaded;
    }

    public string Kind => PaneKinds.SleepWake;

    public string Title { get; }

    public event EventHandler? Changed;

    public SleepWakePaneState State { get; private set; }

    public SleepSnapshot? Snapshot { get; private set; }

    public string Note { get; private set; } = string.Empty;

    /// <summary>True when the server said this viewer may force a wake or a sleep.</summary>
    public bool CanForce => Snapshot?.CanForce ?? false;

    /// <summary>Rows with the ones that need a person first: failed, then waking, draining, asleep, running, never-sleeps.</summary>
    public IReadOnlyList<SleepRow> Rows => Snapshot?.Rows
        .OrderBy(r => r.State switch { SleepStateKind.Failed => 0, SleepStateKind.Waking => 1, SleepStateKind.Draining => 2, SleepStateKind.Sleeping => 3, SleepStateKind.Running => 4, _ => 5 })
        .ThenBy(r => r.ServiceId, StringComparer.Ordinal)
        .ToList() ?? [];

    public string StatusText => State switch
    {
        SleepWakePaneState.NotLoaded => "Loading sleep and wake",
        SleepWakePaneState.NotConnected => "Sleep and wake is not connected to this client.",
        SleepWakePaneState.ModuleAbsent => "This server has no sleep-wake module.",
        SleepWakePaneState.Denied => "The server did not let you read sleep and wake.",
        SleepWakePaneState.Unreachable when Snapshot is null => "Sleep and wake could not be reached. Try again.",
        SleepWakePaneState.Unreachable => "Sleep and wake could not be reached. This is the last reading and may be out of date.",
        _ => $"{Rows.Count(r => r.State == SleepStateKind.Sleeping)} asleep, {Rows.Count(r => r.State == SleepStateKind.Failed)} failed to wake, of {Rows.Count} services",
    };

    /// <summary>A row in words.</summary>
    public static string Describe(SleepRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var parts = new List<string> { $"{row.ServiceId}: {SleepWords.State(row.State)}. {SleepWords.Meaning(row.State)}", SleepWords.Policy(row.Policy) };
        if (row.NextWakeAt is { } next)
        {
            parts.Add($"Next scheduled wake {next:u}");
        }

        parts.Add(row.WakesLastHour == 1 ? "1 wake in the last hour" : $"{row.WakesLastHour} wakes in the last hour");
        if (!string.IsNullOrWhiteSpace(row.Reason))
        {
            parts.Add("Reason: " + row.Reason);
        }

        return string.Join(". ", parts);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_feed is null)
        {
            State = SleepWakePaneState.NotConnected;
            Raise();
            return;
        }

        var read = await _feed.ReadAsync(cancellationToken).ConfigureAwait(true);
        switch (read.Outcome)
        {
            case SleepOutcome.Ok when read.Snapshot is { } snapshot:
                Snapshot = snapshot;
                State = SleepWakePaneState.Available;
                break;
            case SleepOutcome.ModuleAbsent:
                Snapshot = null;
                State = SleepWakePaneState.ModuleAbsent;
                break;
            case SleepOutcome.Denied:
                Snapshot = null;
                State = SleepWakePaneState.Denied;
                break;
            default:
                State = SleepWakePaneState.Unreachable;
                break;
        }

        Raise();
    }

    /// <summary>Forces a wake. Refused here without a reason, for a viewer who may not force, or for a service that is not asleep or failed.</summary>
    public Task ForceWakeAsync(SleepRow row, string reason, CancellationToken cancellationToken = default) =>
        ActAsync(row, reason, row.CanForceWake, "Only a sleeping or failed service can be woken.", (f, c) => f.ForceWakeAsync(row.ServiceId, reason.Trim(), c), "Woke", cancellationToken);

    /// <summary>Puts a running service to sleep. Refused here without a reason, for a viewer who may not force, or for a service whose policy is never.</summary>
    public Task SleepNowAsync(SleepRow row, string reason, CancellationToken cancellationToken = default) =>
        ActAsync(row, reason, row.CanSleepNow, "Only a running service whose policy allows sleep can be put to sleep.", (f, c) => f.SleepNowAsync(row.ServiceId, reason.Trim(), c), "Asked to sleep", cancellationToken);

    private async Task ActAsync(
        SleepRow row,
        string reason,
        bool allowed,
        string notAllowed,
        Func<ISleepWakeFeed, CancellationToken, ValueTask<SleepActionResult>> call,
        string done,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(reason);
        if (_feed is null || !CanForce)
        {
            Note = "You may not force a wake or a sleep.";
            Raise();
            return;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            Note = "Give a reason. It is recorded in the audit log.";
            Raise();
            return;
        }

        if (!allowed)
        {
            Note = notAllowed;
            Raise();
            return;
        }

        var result = await call(_feed, cancellationToken).ConfigureAwait(true);
        Note = result.Outcome switch
        {
            SleepOutcome.Ok => $"{done} {row.ServiceId}.",
            SleepOutcome.Refused => $"The server refused: {(string.IsNullOrWhiteSpace(result.Reason) ? "a rule forbids it" : result.Reason)}.",
            SleepOutcome.Denied => "You may not do that.",
            SleepOutcome.Failed => $"{row.ServiceId} did not complete the change.",
            _ => "The server could not be reached. Nothing changed.",
        };
        Raise();
        if (result.Outcome == SleepOutcome.Ok)
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
