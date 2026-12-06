using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>One incoming object: its target and the fields the source carries (doc 76 section 6.2).</summary>
/// <param name="TargetKind">The target kind, as <see cref="IReimportTarget.Kind"/>.</param>
/// <param name="TargetId">The id of the object in the target.</param>
/// <param name="Fields">Only the fields the source carries. A field it does not carry is never a request to clear it.</param>
/// <param name="GroupKey">Optional key under which conflicts are reviewed together (doc 76 section 7).</param>
public sealed record ReimportRecord(
    string TargetKind, string TargetId, IReadOnlyDictionary<string, string?> Fields, string? GroupKey = null);

/// <summary>A re-import submission: a source file or import job, already tied to its round-trip token.</summary>
/// <param name="SubmittedBy">Who submitted.</param>
/// <param name="RoundTripToken">The signed token embedded in the source. Missing means the submission is rejected.</param>
/// <param name="SourceSha256">Hash of the source bytes, kept on the session.</param>
/// <param name="Records">The incoming objects, already parsed by the sandboxed importer.</param>
public sealed record ReimportSubmission(
    Principal SubmittedBy, string? RoundTripToken, string SourceSha256, IReadOnlyList<ReimportRecord> Records);

/// <summary>Where a session is (doc 76 section 6.3, <c>reimport_session.state</c>).</summary>
public enum ReimportSessionState
{
    /// <summary>The source is being checked and parsed.</summary>
    Scanning,

    /// <summary>The diff is computed.</summary>
    Diffed,

    /// <summary>At least one conflict waits for a human.</summary>
    AwaitingReview,

    /// <summary>Fields are being written.</summary>
    Committing,

    /// <summary>All clean fields are applied and no conflict is open.</summary>
    Complete,

    /// <summary>The session expired or was dropped.</summary>
    Abandoned,

    /// <summary>The submission was rejected or a write failed. <see cref="ReimportSession.Error"/> says why.</summary>
    Failed,
}

/// <summary>Stable codes for a rejected submission. A rejection never writes to any target.</summary>
public static class ReimportErrors
{
    /// <summary>No token in the source. Never treated as "overwrite everything with ours".</summary>
    public const string MissingToken = "token_missing";

    /// <summary>The token is malformed, forged, expired or unknown, or no verifier is bound (fail closed).</summary>
    public const string TokenRejected = "token_rejected";

    /// <summary>The token verified but its snapshot base is gone. Rejected, never overwritten (doc 76 section 6.3).</summary>
    public const string MissingSnapshot = "snapshot_missing";

    /// <summary>The snapshot passed its expiry.</summary>
    public const string SnapshotExpired = "snapshot_expired";

    /// <summary>The content scan refused the source (doc 76 section 6.6).</summary>
    public const string ScanRefused = "scan_refused";

    /// <summary>More conflicts than <c>reimport.max_conflicts_per_session</c>.</summary>
    public const string TooManyConflicts = "too_many_conflicts";

    /// <summary>The submission has no records, or is malformed.</summary>
    public const string InvalidSubmission = "invalid_submission";

    /// <summary>A target write failed during commit.</summary>
    public const string WriteFailed = "write_failed";
}

/// <summary>A conflict's review state (doc 76 section 6.3).</summary>
public enum ConflictState
{
    /// <summary>Waiting for a human.</summary>
    Open,

    /// <summary>A human decided.</summary>
    Resolved,

    /// <summary>Ours changed after the diff, so the human must decide again against the new ours.</summary>
    Stale,
}

/// <summary>One stored conflict (<c>reimport_conflict</c>).</summary>
public sealed record ReimportConflict(
    Guid ConflictId, Guid SessionId, string TargetKind, string TargetId, string Field,
    string? Base, string? Ours, string? Theirs, string? GroupKey,
    ConflictState State = ConflictState.Open,
    ConflictChoice? Choice = null, string? ManualValue = null,
    Principal? DecidedBy = null, Principal? OnBehalfOf = null, DateTimeOffset? DecidedAt = null);

/// <summary>A persisted session (<c>reimport_session</c>) with its conflicts and rejected fields. The server owns it, so a closed pane loses nothing.</summary>
public sealed record ReimportSession(
    Guid SessionId, Guid? SnapshotId, Principal SubmittedBy, ReimportSessionState State,
    int FieldsApplied, int ConflictsTotal, int ConflictsOpen, string SourceSha256,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt)
{
    /// <summary>Theirs values that could not be read as the field's type. Reported, never written.</summary>
    public IReadOnlyList<RejectedField> Rejected { get; init; } = [];

    /// <summary>The stable code of the rejection or failure, or null.</summary>
    public string? Error { get; init; }

    /// <summary>The session's conflicts.</summary>
    public IReadOnlyList<ReimportConflict> Conflicts { get; init; } = [];
}

/// <summary>A human's decision on one conflict.</summary>
public sealed record ConflictDecision(ConflictChoice Choice, string? ManualValue = null);

/// <summary>What happened to a decision.</summary>
public enum ConflictDecisionOutcome
{
    /// <summary>The decision was recorded and its write, if any, landed.</summary>
    Applied,

    /// <summary>Ours changed after the diff. The conflict is stale and nothing was written.</summary>
    Stale,

    /// <summary>No such conflict.</summary>
    NotFound,

    /// <summary>The conflict already has a decision.</summary>
    AlreadyDecided,

    /// <summary>The target does not offer that choice (an append-only target offers no overwrite and no manual value).</summary>
    ChoiceNotOffered,

    /// <summary>A manual value choice without a value.</summary>
    InvalidDecision,

    /// <summary>The target refused the write (a gate or floor). Shown to the human, never forced.</summary>
    TargetRefused,

    /// <summary>On-behalf-of is disabled or the decider may not act for that principal.</summary>
    OnBehalfOfRefused,

    /// <summary>A group decision without the explicit confirmation of exactly that group.</summary>
    GroupNotConfirmed,

    /// <summary>The session is not open for review.</summary>
    SessionNotOpen,
}

/// <summary>The result of <see cref="IReimportService.DecideAsync"/>.</summary>
public sealed record ConflictDecisionResult(ConflictDecisionOutcome Outcome, ReimportConflict? Conflict, string? Detail = null);

/// <summary>The re-import service (doc 76 section 6.2).</summary>
public interface IReimportService
{
    /// <summary>Verifies the token, diffs against the snapshot base and, with no conflict (or with commit-clean-first), writes clean fields. A rejection is a failed session, never an exception.</summary>
    ValueTask<ReimportSession> SubmitAsync(ReimportSubmission submission, CancellationToken ct);

    /// <summary>The caller's own sessions that still wait for review, so a closed pane can resume (doc 76 section 7). Expired sessions are abandoned and left out.</summary>
    ValueTask<IReadOnlyList<ReimportSession>> ListOpenAsync(Principal submittedBy, CancellationToken ct);

    /// <summary>Reads a session with its conflicts.</summary>
    ValueTask<ReimportSession?> GetAsync(Guid sessionId, CancellationToken ct);

    /// <summary>Decides one conflict. Never applied against an ours the human did not see.</summary>
    ValueTask<ConflictDecisionResult> DecideAsync(
        Guid conflictId, ConflictDecision decision, Principal decidedBy, Principal? onBehalfOf, CancellationToken ct);

    /// <summary>
    /// Decides every open conflict of one group with one choice, only when <paramref name="confirmedGroupKey"/> names exactly
    /// <paramref name="groupKey"/> (doc 76 section 7: no accept-all, one explicit confirmation covers exactly that group).
    /// </summary>
    ValueTask<IReadOnlyList<ConflictDecisionResult>> DecideGroupAsync(
        Guid sessionId, string groupKey, ConflictChoice choice, string confirmedGroupKey,
        Principal decidedBy, Principal? onBehalfOf, CancellationToken ct);

    /// <summary>Writes any clean fields not yet written and completes the session when no conflict is open.</summary>
    ValueTask<ReimportSession> CommitAsync(Guid sessionId, Principal by, CancellationToken ct);
}
