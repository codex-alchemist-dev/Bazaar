using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Watchdog;

/// <summary>What the sub-view shows instead of, or above, its rows.</summary>
public enum WatchdogPaneState
{
    NotLoaded,
    Available,

    /// <summary>The head supplied no feed. The sub-view says so and shows no row.</summary>
    NotConnected,

    /// <summary>The server has no watchdog module.</summary>
    ModuleAbsent,
    Denied,
    Unreachable,
}

/// <summary>
/// The Watchdog Monitor sub-view (docs/design/75 WP15): which services are alive, silent, starting, not seen yet or suspended on purpose,
/// worst first, with their versions. It is read-only and has no restart or kill control, as the module has none: the detector is never the
/// actor. A reading older than <see cref="StaleAfter"/> is shown as not live, never as the current state. Call on the UI thread.
/// </summary>
public sealed class WatchdogPaneViewModel : IPaneViewModel
{
    private readonly IWatchdogFeed? _feed;
    private readonly TimeProvider _time;

    public WatchdogPaneViewModel(IWatchdogFeed? feed, TimeProvider? time = null, TimeSpan? staleAfter = null, string? title = null)
    {
        _feed = feed;
        _time = time ?? TimeProvider.System;
        StaleAfter = staleAfter ?? TimeSpan.FromSeconds(30);
        Title = title ?? "Watchdog";
        State = feed is null ? WatchdogPaneState.NotConnected : WatchdogPaneState.NotLoaded;
    }

    public string Kind => PaneKinds.Watchdog;

    public string Title { get; }

    public event EventHandler? Changed;

    /// <summary>How old a reading may be before it is shown as not live.</summary>
    public TimeSpan StaleAfter { get; }

    public WatchdogPaneState State { get; private set; }

    public WatchdogSnapshot? Snapshot { get; private set; }

    /// <summary>The rows, the states that need a person first, then by service and instance.</summary>
    public IReadOnlyList<WatchdogRow> Rows => Snapshot?.Rows
        .OrderBy(r => WatchdogWords.Rank(r.Liveness))
        .ThenByDescending(r => r.Critical)
        .ThenBy(r => r.ServiceId, StringComparer.Ordinal)
        .ThenBy(r => r.InstanceId, StringComparer.Ordinal)
        .ToList() ?? [];

    /// <summary>True when the reading on screen is older than <see cref="StaleAfter"/>: its states are not to be trusted as current.</summary>
    public bool IsStale => Snapshot is { } s && _time.GetUtcNow() - s.CheckedAt > StaleAfter;

    public string StatusText
    {
        get
        {
            switch (State)
            {
                case WatchdogPaneState.NotLoaded:
                    return "Loading the watchdog";
                case WatchdogPaneState.NotConnected:
                    return "The watchdog is not connected to this client.";
                case WatchdogPaneState.ModuleAbsent:
                    return "This server has no watchdog module.";
                case WatchdogPaneState.Denied:
                    return "The server did not let you read the watchdog.";
                case WatchdogPaneState.Unreachable when Snapshot is null:
                    return "The watchdog could not be reached. Try again.";
            }

            var silent = Rows.Count(r => r.Liveness == LivenessKind.Silent);
            var core = silent == 0 ? $"{Rows.Count} instances, none silent" : $"{silent} silent of {Rows.Count} instances";
            if (State == WatchdogPaneState.Unreachable)
            {
                return core + ". The watchdog could not be reached, so this is the last reading and may be out of date.";
            }

            return IsStale ? core + ". This reading is old and may not be current." : core;
        }
    }

    /// <summary>"3 min ago" style age of the reading, or empty.</summary>
    public string ReadingAge
    {
        get
        {
            if (Snapshot is not { } s)
            {
                return string.Empty;
            }

            var age = _time.GetUtcNow() - s.CheckedAt;
            return age.TotalSeconds < 1 ? "Checked just now" : age.TotalMinutes < 1 ? $"Checked {(int)age.TotalSeconds} s ago" : age.TotalHours < 1 ? $"Checked {(int)age.TotalMinutes} min ago" : $"Checked {(int)age.TotalHours} h ago";
        }
    }

    /// <summary>A row in words: the state, and for a silent one how long and the limit.</summary>
    public static string Describe(WatchdogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var detail = row.Liveness == LivenessKind.Silent ? $" for {(int)row.SilentForSeconds} s (limit {row.TimeoutSeconds} s)" : string.Empty;
        return $"{row.ServiceId} ({row.InstanceId}), version {row.Version}: {WatchdogWords.Word(row.Liveness)}{detail}. {WatchdogWords.Meaning(row.Liveness)}";
    }

    /// <summary>Services that run more than one version at once. That is information during a hot swap, not a conflict.</summary>
    public IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>> MixedVersions => Snapshot?.FleetVersions.Where(p => p.Value.Count > 1).OrderBy(p => p.Key, StringComparer.Ordinal).ToList() ?? [];

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_feed is null)
        {
            State = WatchdogPaneState.NotConnected;
            Raise();
            return;
        }

        var read = await _feed.ReadAsync(cancellationToken).ConfigureAwait(true);
        switch (read.Outcome)
        {
            case WatchdogOutcome.Ok when read.Snapshot is { } snapshot:
                Snapshot = snapshot;
                State = WatchdogPaneState.Available;
                break;
            case WatchdogOutcome.ModuleAbsent:
                Snapshot = null;
                State = WatchdogPaneState.ModuleAbsent;
                break;
            case WatchdogOutcome.Denied:
                Snapshot = null;
                State = WatchdogPaneState.Denied;
                break;
            default:
                // A failed read keeps the last rows on screen, labelled as the last reading.
                State = WatchdogPaneState.Unreachable;
                break;
        }

        Raise();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
