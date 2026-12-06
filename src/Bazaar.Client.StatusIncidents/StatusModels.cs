namespace Bazaar.Client.StatusIncidents;

/// <summary>Public state of a component (docs/design/77 section 8.1). <c>unknown</c> is never shown as operational (section 8.2).</summary>
public enum ComponentStateKind
{
    Operational,
    Degraded,
    Outage,
    Maintenance,
}

/// <summary>Phase of an incident update.</summary>
public enum PhaseKind
{
    Investigating,
    Identified,
    Monitoring,
    Resolved,
}

/// <summary>Where a draft came from (doc 77 section 16 <c>origin</c>). Agent and Kodo drafts are marked, because their text is not a person's.</summary>
public enum DraftOrigin
{
    User,
    Agent,
    KodoSuggestion,
    Policy,
}

/// <summary>The words for each state, so colour is never the only carrier.</summary>
public static class StatusWords
{
    public static string State(ComponentStateKind state) => state switch
    {
        ComponentStateKind.Operational => "Operational",
        ComponentStateKind.Degraded => "Degraded",
        ComponentStateKind.Outage => "Outage",
        _ => "Maintenance",
    };

    public static string Phase(PhaseKind phase) => phase switch
    {
        PhaseKind.Investigating => "Investigating",
        PhaseKind.Identified => "Identified",
        PhaseKind.Monitoring => "Monitoring",
        _ => "Resolved",
    };

    /// <summary>The marker an origin carries on a draft, or empty for a person's own draft.</summary>
    public static string Origin(DraftOrigin origin) => origin switch
    {
        DraftOrigin.KodoSuggestion => "Suggested, template only",
        DraftOrigin.Agent => "Agent-authored: read it before publishing",
        DraftOrigin.Policy => "Policy template",
        _ => string.Empty,
    };
}

/// <summary>One public component with its state. <paramref name="Reason"/> is the public reason, for example "status unknown".</summary>
public sealed record ComponentLine(string Id, string Name, ComponentStateKind State, string? Reason, bool Overridden);

/// <summary>One draft update of an incident.</summary>
public sealed record DraftUpdate(int Seq, PhaseKind Phase, string Message);

/// <summary>An incident draft, with the updates that would go out with it.</summary>
public sealed record DraftIncident(
    Guid Id,
    string Title,
    DraftOrigin Origin,
    IReadOnlyList<string> ComponentNames,
    IReadOnlyList<DraftUpdate> Updates);

/// <summary>A scheduled maintenance window, listed read-only.</summary>
public sealed record MaintenanceLine(Guid Id, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string> ComponentNames);

/// <summary>How fresh one sink is. A sink that keeps history is flagged, because removed text stays in its history (doc 77 section 5, layer 4).</summary>
public sealed record SinkFreshness(string SinkId, DateTimeOffset? LastSuccessAt, int ConsecutiveFailures, string? LastErrorCode, bool RetainsHistory);

/// <summary>What the viewer may do (doc 77 section 6.1).</summary>
public sealed record StatusRights(bool CanDraft, bool CanPublish, bool CanManageComponents);

/// <summary>Everything the pane reads in one call.</summary>
public sealed record StatusOverview(
    IReadOnlyList<ComponentLine> Components,
    IReadOnlyList<DraftIncident> Drafts,
    IReadOnlyList<MaintenanceLine> Maintenance,
    IReadOnlyList<SinkFreshness> Sinks,
    StatusRights Rights,
    TimeSpan SnapshotValidFor);

/// <summary>Result of the live lint. The rule names are shown, never the matched secret.</summary>
public sealed record LintReport(bool Passed, IReadOnlyList<string> Rules);

/// <summary>One line of the diff from the last snapshot: added, removed or unchanged.</summary>
public sealed record DiffLine(char Kind, string Text);

/// <summary>The exact public page for a draft and the diff from the last snapshot (doc 77 section 5, layer 3).</summary>
public sealed record PublishPreview(Guid IncidentId, string ContentHash, string PublicText, IReadOnlyList<DiffLine> Diff, DateTimeOffset GeneratedAt, DateTimeOffset ValidUntil);

/// <summary>What a call came to. Anything but <see cref="Ok"/> is shown as such.</summary>
public enum StatusOutcome
{
    Ok,
    Denied,
    LintBlocked,
    ApprovalPending,
    NotFound,
    Invalid,
    Unavailable,
}

/// <summary>The result of one call. <paramref name="Rules"/> names the lint rules that blocked a publish.</summary>
public sealed record StatusResult<T>(StatusOutcome Outcome, T? Value = default, IReadOnlyList<string>? Rules = null)
{
    public bool IsOk => Outcome == StatusOutcome.Ok && Value is not null;
}

/// <summary>Builders for <see cref="StatusResult{T}"/>.</summary>
public static class StatusResult
{
    public static StatusResult<T> Ok<T>(T value) => new(StatusOutcome.Ok, value);

    public static StatusResult<T> Of<T>(StatusOutcome outcome, IReadOnlyList<string>? rules = null) => new(outcome, default, rules);
}
