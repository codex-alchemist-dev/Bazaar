using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.StatusIncidents;

/// <summary>What the pane shows instead of, or above, its lists.</summary>
public enum StatusPaneState
{
    NotLoaded,
    Available,

    /// <summary>The head supplied no status port. The pane says so and publishes nothing.</summary>
    NotConnected,
    Denied,
    Unreachable,
}

/// <summary>
/// The Status incidents pane (docs/design/77 section 11.2): components and their state, open drafts (Kodo-suggested ones marked), the
/// editor with live linter messages, the exact public preview, sink freshness, maintenance and publish. Publishing is refused here unless
/// the text passes the server's linter and the person has seen the preview of exactly this text; the server checks again. Fail closed:
/// a linter that cannot be reached counts as a failed lint. Call on the UI thread.
/// </summary>
public sealed class StatusIncidentsPaneViewModel : IPaneViewModel
{
    private readonly IStatusIncidentsPort? _port;
    private readonly TimeProvider _time;
    private string _savedMessage = string.Empty;

    public StatusIncidentsPaneViewModel(IStatusIncidentsPort? port, TimeProvider? time = null, bool publishView = false, string? title = null)
    {
        _port = port;
        _time = time ?? TimeProvider.System;
        PublishView = publishView;
        Title = title ?? "Status incidents";
        State = port is null ? StatusPaneState.NotConnected : StatusPaneState.NotLoaded;
    }

    public string Kind => PublishView ? PaneKinds.StatusPublish : PaneKinds.StatusIncidents;

    public string Title { get; }

    public event EventHandler? Changed;

    /// <summary>True when opened by the publish command: the view leads with the preview and publish control.</summary>
    public bool PublishView { get; }

    public StatusPaneState State { get; private set; }

    public StatusOverview? Overview { get; private set; }

    public DraftIncident? Selected { get; private set; }

    public PhaseKind EditorPhase { get; private set; } = PhaseKind.Investigating;

    public string EditorText { get; private set; } = string.Empty;

    /// <summary>The live lint of the editor text. Null until the editor has been used.</summary>
    public LintReport? Lint { get; private set; }

    /// <summary>The preview of the text as saved, or null when none was fetched or the text changed since.</summary>
    public PublishPreview? Preview { get; private set; }

    public string Note { get; private set; } = string.Empty;

    public StatusRights Rights => Overview?.Rights ?? new StatusRights(false, false, false);

    /// <summary>True when the editor text differs from the saved text.</summary>
    public bool Dirty => !string.Equals(EditorText, _savedMessage, StringComparison.Ordinal);

    /// <summary>The publish control is live only when the viewer may publish, the lint passed, the text is saved and its preview is on screen.</summary>
    public bool CanPublish => Rights.CanPublish && Selected is not null && Lint is { Passed: true } && !Dirty && Preview is not null && State == StatusPaneState.Available;

    public string StatusText => State switch
    {
        StatusPaneState.NotLoaded => "Loading status",
        StatusPaneState.NotConnected => "Status incidents are not connected to this client.",
        StatusPaneState.Denied => "The server did not let you read the status module.",
        StatusPaneState.Unreachable => Overview is null ? "The status module could not be reached. Try again." : "The status module could not be reached. Showing the last read.",
        _ => $"{Overview?.Components.Count ?? 0} components, {Overview?.Drafts.Count ?? 0} drafts",
    };

    /// <summary>The sink line: success age, failures, and the history warning, all in words.</summary>
    public string SinkLine(SinkFreshness sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var parts = new List<string> { sink.SinkId };
        if (sink.LastSuccessAt is not { } at)
        {
            parts.Add("never published");
        }
        else
        {
            var age = _time.GetUtcNow() - at;
            var ageText = age.TotalMinutes < 1 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} d ago";
            var stale = Overview is { } o && age > o.SnapshotValidFor;
            parts.Add($"last published {ageText}{(stale ? " (stale: the page may show out-of-date state)" : string.Empty)}");
        }

        if (sink.ConsecutiveFailures > 0)
        {
            parts.Add($"failing: {sink.ConsecutiveFailures} in a row{(sink.LastErrorCode is { } code ? ", " + code : string.Empty)}");
        }

        if (sink.RetainsHistory)
        {
            parts.Add("keeps history: removing text later does not erase it");
        }

        return string.Join("; ", parts);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null)
        {
            State = StatusPaneState.NotConnected;
            Raise();
            return;
        }

        var result = await _port.OverviewAsync(cancellationToken).ConfigureAwait(true);
        switch (result.Outcome)
        {
            case StatusOutcome.Ok when result.Value is { } overview:
                Overview = overview;
                State = StatusPaneState.Available;
                if (Selected is { } open)
                {
                    Selected = overview.Drafts.FirstOrDefault(d => d.Id == open.Id);
                }

                break;
            case StatusOutcome.Denied:
                Overview = null;
                State = StatusPaneState.Denied;
                break;
            default:
                State = StatusPaneState.Unreachable;
                break;
        }

        Raise();
    }

    /// <summary>Opens a draft in the editor with its latest update. Clears the lint and the preview.</summary>
    public void Select(DraftIncident draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        Selected = draft;
        var last = draft.Updates.OrderBy(u => u.Seq).LastOrDefault();
        _savedMessage = last?.Message ?? string.Empty;
        EditorText = _savedMessage;
        EditorPhase = last?.Phase ?? PhaseKind.Investigating;
        Lint = null;
        Preview = null;
        Note = string.Empty;
        Raise();
    }

    /// <summary>Sets the editor text and lints it live. Editing drops the preview, so a publish always follows a preview of the exact text.</summary>
    public async Task EditAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_port is null || Selected is not { } draft || !Rights.CanDraft)
        {
            Note = "You may not edit drafts.";
            Raise();
            return;
        }

        EditorText = text;
        Preview = null;
        var result = await _port.LintAsync(draft.Id, text, cancellationToken).ConfigureAwait(true);
        Lint = result.IsOk ? result.Value : new LintReport(false, ["linter-unavailable"]);
        Raise();
    }

    public void SetPhase(PhaseKind phase)
    {
        EditorPhase = phase;
        Preview = null;
        Raise();
    }

    /// <summary>Saves the editor text as a new revision. Refused unless it passed the lint.</summary>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null || Selected is not { } draft || !Rights.CanDraft || Lint is not { Passed: true })
        {
            Note = "Fix the linter messages before saving.";
            Raise();
            return;
        }

        var seq = draft.Updates.OrderBy(u => u.Seq).LastOrDefault()?.Seq ?? 1;
        var result = await _port.SaveUpdateAsync(draft.Id, seq, EditorPhase, EditorText, cancellationToken).ConfigureAwait(true);
        if (result.IsOk)
        {
            Selected = result.Value;
            _savedMessage = EditorText;
            Note = "Saved.";
        }
        else
        {
            Note = result.Outcome == StatusOutcome.LintBlocked ? "The server's linter blocked the text: " + string.Join(", ", result.Rules ?? []) : "The draft could not be saved.";
        }

        Raise();
    }

    /// <summary>Fetches the exact public page for the saved draft and the diff from the last snapshot.</summary>
    public async Task PreviewAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null || Selected is not { } draft)
        {
            return;
        }

        if (Dirty)
        {
            Note = "Save the draft first. The preview shows the saved text.";
            Raise();
            return;
        }

        var result = await _port.PreviewAsync(draft.Id, cancellationToken).ConfigureAwait(true);
        Preview = result.IsOk ? result.Value : null;
        Note = result.IsOk ? string.Empty : "The preview could not be built, so nothing can be published.";
        Raise();
    }

    /// <summary>Publishes the previewed draft. Local checks first; the server's linter and approval gate still decide.</summary>
    public async Task PublishAsync(CancellationToken cancellationToken = default)
    {
        if (!CanPublish || _port is null || Selected is not { } draft || Preview is not { } preview)
        {
            Note = Rights.CanPublish ? "Lint, save and preview the draft before publishing." : "You may not publish.";
            Raise();
            return;
        }

        var result = await _port.PublishAsync(draft.Id, preview.ContentHash, cancellationToken).ConfigureAwait(true);
        Note = result.Outcome switch
        {
            StatusOutcome.Ok => "Published.",
            StatusOutcome.ApprovalPending => "Waiting for the owner's approval. Nothing went out.",
            StatusOutcome.LintBlocked => "The server's linter blocked the text: " + string.Join(", ", result.Rules ?? []),
            StatusOutcome.Denied => "You may not publish.",
            StatusOutcome.Invalid => "The draft changed since the preview. Preview it again.",
            StatusOutcome.NotFound => "That draft is gone.",
            _ => "The server could not be reached. Nothing went out.",
        };
        if (result.Outcome == StatusOutcome.Ok)
        {
            Selected = null;
            Preview = null;
            Lint = null;
            await RefreshAsync(cancellationToken).ConfigureAwait(true);
            return;
        }

        if (result.Outcome == StatusOutcome.Invalid)
        {
            Preview = null;
        }

        Raise();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
