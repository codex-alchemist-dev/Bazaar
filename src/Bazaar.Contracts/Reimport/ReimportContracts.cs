namespace Bazaar.Contracts.Reimport;

/// <summary>
/// The re-import routes the client and the server share (docs/design/76 sections 6.7 and 7). Paths are rooted. Every route answers a
/// <see cref="ReimportReplyDto"/> body, also on a refusal, so an error is data and never a bare status.
/// </summary>
public static class ReimportRoutes
{
    /// <summary>The route root.</summary>
    public const string Root = "/api/reimport/v1";

    /// <summary><c>GET</c>: the viewer's sessions that still wait for review (<see cref="ReimportReplyDto.Sessions"/>).</summary>
    public const string Sessions = Root + "/sessions";

    /// <summary><c>GET</c> template: one session with its conflicts (<see cref="ReimportReplyDto.View"/>).</summary>
    public const string SessionTemplate = Root + "/sessions/{sessionId:guid}";

    /// <summary><c>POST</c> template: decide one conflict, body <see cref="DecideRequestDto"/>.</summary>
    public const string DecideTemplate = Root + "/sessions/{sessionId:guid}/conflicts/{conflictId:guid}/decide";

    /// <summary><c>POST</c> template: decide one group, body <see cref="GroupDecideRequestDto"/>.</summary>
    public const string DecideGroupTemplate = Root + "/sessions/{sessionId:guid}/decide-group";

    /// <summary><c>POST</c> template: commit the session. Refused while any conflict is undecided.</summary>
    public const string CommitTemplate = Root + "/sessions/{sessionId:guid}/commit";

    /// <summary>The path of one session.</summary>
    public static string Session(Guid sessionId) => $"{Root}/sessions/{sessionId:D}";

    /// <summary>The decide path of one conflict.</summary>
    public static string Decide(Guid sessionId, Guid conflictId) => $"{Root}/sessions/{sessionId:D}/conflicts/{conflictId:D}/decide";

    /// <summary>The group decide path of one session.</summary>
    public static string DecideGroup(Guid sessionId) => $"{Root}/sessions/{sessionId:D}/decide-group";

    /// <summary>The commit path of one session.</summary>
    public static string Commit(Guid sessionId) => $"{Root}/sessions/{sessionId:D}/commit";
}

/// <summary>The outcome names a reply carries (<see cref="ReimportReplyDto.Outcome"/>).</summary>
public static class ReimportOutcomes
{
    /// <summary>The call worked.</summary>
    public const string Ok = "ok";

    /// <summary>The caller may not do this.</summary>
    public const string Denied = "denied";

    /// <summary>No such session or conflict, or not the caller's.</summary>
    public const string NotFound = "not_found";

    /// <summary>Ours changed after the diff. Nothing was written; the reply carries the fresh view.</summary>
    public const string Stale = "stale";

    /// <summary>A rule refused it (not awaiting review, undecided conflicts, unconfirmed group, bad input). <see cref="ReimportReplyDto.Detail"/> says which.</summary>
    public const string Refused = "refused";

    /// <summary>The module or a store is not available.</summary>
    public const string Unavailable = "unavailable";
}

/// <summary>One field in conflict. <see cref="State"/> is open, resolved or stale; <see cref="Choice"/> is take_theirs, keep_ours or manual_value.</summary>
public sealed record ReimportConflictDto(
    Guid ConflictId,
    string TargetKind,
    string TargetId,
    string Field,
    string? Base,
    string? Ours,
    string? Theirs,
    string? GroupKey,
    string State,
    string? Choice,
    string? ManualValue);

/// <summary>A session of one re-import (doc 76 section 6.3).</summary>
public sealed record ReimportSessionDto(
    Guid SessionId,
    string Label,
    string State,
    int FieldsApplied,
    int ConflictsTotal,
    int ConflictsOpen,
    DateTimeOffset ExpiresAt);

/// <summary>A session with its conflicts.</summary>
public sealed record ReimportSessionViewDto(ReimportSessionDto Session, IReadOnlyList<ReimportConflictDto> Conflicts);

/// <summary>
/// One decision. <see cref="ObservedOurs"/> is the ours value the person saw; the server answers stale if it has changed.
/// <see cref="OnBehalfOf"/> is an optional <c>kind:id</c> principal text; the actor is always the authenticated caller.
/// </summary>
public sealed record DecideRequestDto(string Choice, string? ManualValue, string? ObservedOurs, string? OnBehalfOf = null);

/// <summary>
/// One explicit group decision (doc 76 section 7). <see cref="ReviewedConflictIds"/> names exactly the open conflicts of the group the
/// person reviewed; a set that differs from the group's open conflicts at the moment of the call is refused.
/// </summary>
public sealed record GroupDecideRequestDto(string GroupKey, string ConfirmedGroupKey, string Choice, IReadOnlyList<Guid> ReviewedConflictIds, string? OnBehalfOf = null);

/// <summary>The body of every re-import reply.</summary>
public sealed record ReimportReplyDto(
    string Outcome,
    ReimportSessionViewDto? View = null,
    IReadOnlyList<ReimportSessionDto>? Sessions = null,
    string? Detail = null);
