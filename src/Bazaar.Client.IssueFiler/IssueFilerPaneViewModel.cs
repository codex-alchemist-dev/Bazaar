using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.IssueFiler;

/// <summary>What the pane shows instead of, or above, its content.</summary>
public enum IssueFilerPaneState
{
    NotLoaded,
    Available,

    /// <summary>The head supplied no Issue Filer port. The pane says so and decides nothing.</summary>
    NotConnected,

    /// <summary>The list route answered 404: the module is not installed on this server.</summary>
    NotInstalled,
    Denied,
    Unreachable,
}

/// <summary>
/// The Issue Filer Holds pane (docs/design/70 section 12): the drafts that wait for a decision, each with the exact redacted text the
/// server stored. It renders what the server computed and never edits a draft. Approve and reject are separate explicit actions on one
/// hold; every outcome, a refusal included, is kept as words in <see cref="Note"/>. Call on the UI thread.
/// </summary>
public sealed class IssueFilerPaneViewModel : IPaneViewModel
{
    private readonly IIssueFilerPort? _port;
    private List<HoldInfo> _holds = [];
    private bool _busy;

    public IssueFilerPaneViewModel(IIssueFilerPort? port, string? title = null)
    {
        _port = port;
        Title = title ?? "Issue holds";
        State = port is null ? IssueFilerPaneState.NotConnected : IssueFilerPaneState.NotLoaded;
    }

    public string Kind => PaneKinds.IssueFilerHolds;

    public string Title { get; }

    public event EventHandler? Changed;

    public IssueFilerPaneState State { get; private set; }

    /// <summary>The holds that wait for a decision, in the server's order.</summary>
    public IReadOnlyList<HoldInfo> Holds => _holds;

    /// <summary>The last outcome in words, or empty.</summary>
    public string Note { get; private set; } = string.Empty;

    public string StatusText => State switch
    {
        IssueFilerPaneState.NotLoaded => "Loading issue holds",
        IssueFilerPaneState.NotConnected => "Issue Filer is not connected to this client.",
        IssueFilerPaneState.NotInstalled => "Issue Filer is not installed on this server.",
        IssueFilerPaneState.Denied => "The server did not let you review issue holds.",
        IssueFilerPaneState.Unreachable => "Issue holds could not be reached. Try again.",
        _ => _holds.Count == 0 ? "No issue is on hold." : $"{_holds.Count} issue{(_holds.Count == 1 ? string.Empty : "s")} on hold, waiting for a decision",
    };

    /// <summary>Lists the pending holds.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null)
        {
            State = IssueFilerPaneState.NotConnected;
            Raise();
            return;
        }

        var result = await _port.ListHoldsAsync(cancellationToken).ConfigureAwait(true);
        switch (result.Outcome)
        {
            case IssueFilerOutcome.Ok when result.Holds is { } holds:
                _holds = [.. holds];
                State = IssueFilerPaneState.Available;
                break;
            case IssueFilerOutcome.NotFound:
                _holds = [];
                State = IssueFilerPaneState.NotInstalled;
                break;
            case IssueFilerOutcome.Denied:
                _holds = [];
                State = IssueFilerPaneState.Denied;
                break;
            default:
                State = IssueFilerPaneState.Unreachable;
                break;
        }

        Raise();
    }

    /// <summary>Approves one hold, which files its stored redacted draft.</summary>
    public Task ApproveAsync(HoldInfo hold, CancellationToken cancellationToken = default) => DecideAsync(hold, approve: true, cancellationToken);

    /// <summary>Rejects one hold. Nothing is sent.</summary>
    public Task RejectAsync(HoldInfo hold, CancellationToken cancellationToken = default) => DecideAsync(hold, approve: false, cancellationToken);

    private async Task DecideAsync(HoldInfo hold, bool approve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hold);
        if (_port is null || State != IssueFilerPaneState.Available || _busy)
        {
            return;
        }

        // One decision at a time, so a double press never sends a second approval.
        _busy = true;
        try
        {
            var result = approve
                ? await _port.ApproveAsync(hold.HoldId, cancellationToken).ConfigureAwait(true)
                : await _port.RejectAsync(hold.HoldId, cancellationToken).ConfigureAwait(true);
            var detail = string.IsNullOrWhiteSpace(result.Detail) ? string.Empty : " " + result.Detail;
            switch (result.Outcome)
            {
                case IssueFilerOutcome.Filed:
                    Remove(hold);
                    Note = $"Filed: {hold.Title}.{detail}";
                    break;
                case IssueFilerOutcome.Adopted:
                    Remove(hold);
                    Note = $"Adopted an issue that already existed for: {hold.Title}. Nothing new was filed.{detail}";
                    break;
                case IssueFilerOutcome.Rejected:
                    Remove(hold);
                    Note = $"Rejected: {hold.Title}. Nothing was sent.{detail}";
                    break;
                case IssueFilerOutcome.NotFound:
                    Remove(hold);
                    Note = $"Not found: {hold.Title} was already decided or has expired.{detail}";
                    break;
                case IssueFilerOutcome.Denied:
                    Note = $"Denied: you may not decide {hold.Title}.{detail}";
                    break;
                case IssueFilerOutcome.Deferred:
                    Note = $"Deferred: a rate cap stopped filing {hold.Title}. It stays on hold.{detail}";
                    break;
                case IssueFilerOutcome.Failed:
                    Note = $"Failed: {hold.Title} was not filed. It stays on hold.{detail}";
                    break;
                default:
                    Note = $"Unavailable: the server could not be reached or the module is off. {hold.Title} stays on hold.{detail}";
                    break;
            }
        }
        finally
        {
            _busy = false;
        }

        Raise();
    }

    private void Remove(HoldInfo hold) => _holds.RemoveAll(h => h.HoldId == hold.HoldId);

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
