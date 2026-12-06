using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Reimport;

/// <summary>What the pane shows instead of, or above, its content.</summary>
public enum ReimportPaneState
{
    NotLoaded,
    Available,

    /// <summary>The head supplied no re-import port. The pane says so and decides nothing.</summary>
    NotConnected,
    Denied,
    Unreachable,
}

/// <summary>
/// The Re-import pane (docs/design/76 section 7): the three-way review of one session. It renders what the server computed and never
/// derives a conflict. Every decision is per field and explicit. There is no accept-all: the only batch is a group confirmation that names
/// exactly the conflicts reviewed. A decision carries the ours value the person saw, and a stale answer re-presents the field. Call on the
/// UI thread.
/// </summary>
public sealed class ReimportPaneViewModel : IPaneViewModel
{
    private readonly IReimportPort? _port;
    private List<SessionInfo> _sessions = [];

    public ReimportPaneViewModel(IReimportPort? port, string? title = null)
    {
        _port = port;
        Title = title ?? "Re-import";
        State = port is null ? ReimportPaneState.NotConnected : ReimportPaneState.NotLoaded;
    }

    public string Kind => PaneKinds.Reimport;

    public string Title { get; }

    public event EventHandler? Changed;

    public ReimportPaneState State { get; private set; }

    /// <summary>The sessions waiting for review.</summary>
    public IReadOnlyList<SessionInfo> Sessions => _sessions;

    /// <summary>The session open for review, with its conflicts, or null.</summary>
    public SessionView? Current { get; private set; }

    public string Note { get; private set; } = string.Empty;

    /// <summary>The conflicts that still need a decision, in the server's order.</summary>
    public IReadOnlyList<ConflictItem> Pending => Current?.Conflicts.Where(c => c.NeedsDecision).ToList() ?? [];

    /// <summary>Pending conflicts that share a group key, keyed by it. Conflicts with no key are not grouped.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ConflictItem>> Groups =>
        Pending.Where(c => c.GroupKey is not null).GroupBy(c => c.GroupKey!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<ConflictItem>)g.ToList(), StringComparer.Ordinal);

    /// <summary>True when every conflict has a decision, so the session may be committed.</summary>
    public bool CanCommit => State == ReimportPaneState.Available && Current is { } c && c.Conflicts.All(x => !x.NeedsDecision);

    public string StatusText => State switch
    {
        ReimportPaneState.NotLoaded => "Loading re-import sessions",
        ReimportPaneState.NotConnected => "Re-import is not connected to this client.",
        ReimportPaneState.Denied => "The server did not let you review re-imports.",
        ReimportPaneState.Unreachable => "Re-imports could not be reached. Try again.",
        _ when Current is { } c => c.Session.Progress,
        _ => _sessions.Count == 0 ? "No re-import is waiting for review." : $"{_sessions.Count} re-import{(_sessions.Count == 1 ? string.Empty : "s")} waiting for review",
    };

    /// <summary>Lists the sessions that wait for review, and reloads the open one.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null)
        {
            State = ReimportPaneState.NotConnected;
            Raise();
            return;
        }

        var list = await _port.OpenSessionsAsync(cancellationToken).ConfigureAwait(true);
        switch (list.Outcome)
        {
            case ReimportOutcome.Ok when list.Value is { } sessions:
                _sessions = [.. sessions];
                State = ReimportPaneState.Available;
                break;
            case ReimportOutcome.Denied:
                _sessions = [];
                Current = null;
                State = ReimportPaneState.Denied;
                break;
            default:
                State = ReimportPaneState.Unreachable;
                break;
        }

        Raise();
        if (State == ReimportPaneState.Available && Current is { } open)
        {
            await OpenAsync(open.Session.SessionId, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Opens a session. A session closed earlier resumes where it was, because the server holds the decisions.</summary>
    public async Task OpenAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        if (_port is null)
        {
            return;
        }

        var result = await _port.GetAsync(sessionId, cancellationToken).ConfigureAwait(true);
        if (result.IsOk)
        {
            Current = result.Value;
            Note = string.Empty;
        }
        else
        {
            Note = result.Outcome == ReimportOutcome.NotFound ? "That re-import is gone or has expired." : "The session could not be read.";
        }

        Raise();
    }

    /// <summary>Closes the open session. Nothing is lost: it waits on the server.</summary>
    public void Close()
    {
        Current = null;
        Note = string.Empty;
        Raise();
    }

    /// <summary>Decides one field. <paramref name="manualValue"/> is required for <see cref="ConflictChoice.ManualValue"/> and ignored otherwise.</summary>
    public async Task DecideAsync(ConflictItem conflict, ConflictChoice choice, string? manualValue = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        if (_port is null || Current is null)
        {
            return;
        }

        if (!conflict.NeedsDecision)
        {
            Note = "That field is already decided.";
            Raise();
            return;
        }

        if (choice == ConflictChoice.ManualValue && manualValue is null)
        {
            Note = "Type the value to use for this field.";
            Raise();
            return;
        }

        var result = await _port.DecideAsync(conflict.ConflictId, choice, choice == ConflictChoice.ManualValue ? manualValue : null, conflict.Ours, cancellationToken).ConfigureAwait(true);
        switch (result.Outcome)
        {
            case ReimportOutcome.Ok when result.Value is { } view:
                Current = view;
                Note = $"Decided: {conflict.Field}.";
                break;
            case ReimportOutcome.Stale:
                if (result.Value is { } fresh)
                {
                    Current = fresh;
                }

                Note = $"{conflict.Field}: ours changed after you looked. Nothing was applied. The new value is shown, so decide again.";
                break;
            case ReimportOutcome.Denied:
                Note = "You may not decide this field.";
                break;
            case ReimportOutcome.NotFound:
                Note = "That conflict is gone.";
                break;
            case ReimportOutcome.Refused:
                Note = "The server refused the decision.";
                break;
            default:
                Note = "The server could not be reached. The decision was not recorded.";
                break;
        }

        Raise();
    }

    /// <summary>
    /// Decides every conflict of one group the same way, after one explicit confirmation. The confirmation must name exactly the open
    /// conflicts of that group at this moment, so a conflict that joined the group since it was reviewed is never covered. A manual value
    /// is never a group choice. Each field is sent with its own seen ours value; the first refusal stops the rest.
    /// </summary>
    public async Task DecideGroupAsync(GroupConfirmation confirmation, ConflictChoice choice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        if (_port is null || Current is null)
        {
            return;
        }

        if (choice == ConflictChoice.ManualValue)
        {
            Note = "A typed value belongs to one field. Decide those one at a time.";
            Raise();
            return;
        }

        var group = Groups.TryGetValue(confirmation.GroupKey, out var found) ? found : [];
        var current = group.Select(c => c.ConflictId).ToHashSet();
        if (group.Count == 0 || !current.SetEquals(confirmation.ReviewedConflictIds))
        {
            Note = "The group changed since you reviewed it. Review it again.";
            Raise();
            return;
        }

        foreach (var conflict in group)
        {
            await DecideAsync(conflict, choice, null, cancellationToken).ConfigureAwait(true);
            var stillOpen = Current?.Conflicts.FirstOrDefault(c => c.ConflictId == conflict.ConflictId)?.NeedsDecision ?? false;
            if (stillOpen)
            {
                Note = "Stopped at " + conflict.Field + ": " + Note;
                Raise();
                return;
            }
        }

        Note = $"Decided {group.Count} field{(group.Count == 1 ? string.Empty : "s")} in this group.";
        Raise();
    }

    /// <summary>Commits the session. Refused here while any conflict still needs a decision.</summary>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null || Current is not { } open)
        {
            return;
        }

        if (!CanCommit)
        {
            Note = Pending.Count == 1 ? "1 conflict still needs a decision." : $"{Pending.Count} conflicts still need a decision.";
            Raise();
            return;
        }

        var result = await _port.CommitAsync(open.Session.SessionId, cancellationToken).ConfigureAwait(true);
        if (result.IsOk)
        {
            Current = null;
            Note = "Committed.";
            await RefreshAsync(cancellationToken).ConfigureAwait(true);
            return;
        }

        Note = result.Outcome switch
        {
            ReimportOutcome.Stale => "A field changed during commit. Review the session again.",
            ReimportOutcome.Refused => "The server refused the commit.",
            ReimportOutcome.Denied => "You may not commit this re-import.",
            _ => "The server could not be reached. Nothing was committed.",
        };
        if (result.Value is { } fresh)
        {
            Current = fresh;
        }

        Raise();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
