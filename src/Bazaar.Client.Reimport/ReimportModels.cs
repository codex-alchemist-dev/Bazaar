namespace Bazaar.Client.Reimport;

/// <summary>How a conflict is decided, per field (docs/design/76 section 6.2). There is no accept-all.</summary>
public enum ConflictChoice
{
    TakeTheirs,
    KeepOurs,
    ManualValue,
}

/// <summary>State of one conflict as the server holds it (doc 76 section 6.3).</summary>
public enum ConflictState
{
    Open,
    Resolved,

    /// <summary>Ours changed after the diff. The pane shows the new ours and the person decides again.</summary>
    Stale,
}

/// <summary>One field in conflict. The client renders what the server computed and never re-derives it.</summary>
public sealed record ConflictItem(
    Guid ConflictId,
    string TargetKind,
    string TargetId,
    string Field,
    string? Base,
    string? Ours,
    string? Theirs,
    string? GroupKey,
    ConflictState State,
    ConflictChoice? Choice = null,
    string? ManualValue = null)
{
    /// <summary>True for a conflict a person still has to decide: open, or stale and re-presented.</summary>
    public bool NeedsDecision => State != ConflictState.Resolved;
}

/// <summary>A session of one re-import (doc 76 section 6.3). It lives on the server, so a closed pane loses nothing.</summary>
public sealed record SessionInfo(Guid SessionId, string Label, string State, int FieldsApplied, int ConflictsTotal, int ConflictsOpen, DateTimeOffset ExpiresAt)
{
    /// <summary>"12 of 47 conflicts resolved".</summary>
    public string Progress => $"{ConflictsTotal - ConflictsOpen} of {ConflictsTotal} conflicts resolved";
}

/// <summary>A session with its conflicts.</summary>
public sealed record SessionView(SessionInfo Session, IReadOnlyList<ConflictItem> Conflicts);

/// <summary>What a call came to.</summary>
public enum ReimportOutcome
{
    Ok,
    Denied,
    NotFound,

    /// <summary>The conflict is stale: ours changed after the diff. Nothing was written; the response carries the new session view.</summary>
    Stale,

    /// <summary>A rule refused it, for example the session is not awaiting review.</summary>
    Refused,
    Unavailable,
}

/// <summary>The result of one call. On <see cref="ReimportOutcome.Stale"/> the value is the fresh session so the pane can show the new ours.</summary>
public sealed record ReimportResult<T>(ReimportOutcome Outcome, T? Value = default)
{
    public bool IsOk => Outcome == ReimportOutcome.Ok && Value is not null;
}

/// <summary>Builders for <see cref="ReimportResult{T}"/>.</summary>
public static class ReimportResult
{
    public static ReimportResult<T> Ok<T>(T value) => new(ReimportOutcome.Ok, value);

    public static ReimportResult<T> Of<T>(ReimportOutcome outcome, T? value = default) => new(outcome, value);
}

/// <summary>
/// One explicit confirmation for one group (doc 76 section 7). It names exactly the conflicts the person reviewed. A confirmation that
/// does not match the group's open conflicts at the moment of the call is refused.
/// </summary>
public sealed record GroupConfirmation(string GroupKey, IReadOnlySet<Guid> ReviewedConflictIds);
