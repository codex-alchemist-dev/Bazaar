namespace Bazaar.Server.Compliance;

/// <summary>What a data subject asked for (doc 48 section 12).</summary>
public enum DsrKind
{
    /// <summary>A copy of the person's personal fields (JSON plus attachments, doc 33).</summary>
    Export = 0,

    /// <summary>Erasure of the person's personal fields by crypto-erase. Needs the owner's signed approval.</summary>
    Deletion = 1,

    /// <summary>A report of the categories held, the purposes, the recipients and the retention.</summary>
    Access = 2,
}

/// <summary>Where a request stands. Overdue is not a status: it is computed from the due date and the clock (<see cref="DataSubjectRequest.IsOverdue"/>).</summary>
public enum DsrStatus
{
    /// <summary>Received and not started.</summary>
    Open = 0,

    /// <summary>Started. A deletion that is held by a legal hold, or only partly done, stays here until it can finish.</summary>
    InProgress = 1,

    /// <summary>Done. <see cref="DataSubjectRequest.ResultRef"/> says where the result is.</summary>
    Completed = 2,

    /// <summary>Not run. <see cref="DataSubjectRequest.Outcome"/> holds the reason code.</summary>
    Refused = 3,
}

/// <summary>
/// What an erasure run did, as counts and outcome names only (no personal values). Recorded on the request from the
/// <c>ErasureReport</c> so the person's record shows the result.
/// </summary>
/// <param name="KeyOutcome">The person-key outcome name (for example <c>Destroyed</c> or <c>HeldQueued</c>).</param>
/// <param name="ParticipantsRemoved">Participants that removed data.</param>
/// <param name="ParticipantsFailed">Participants that failed.</param>
/// <param name="TombstonesAppended">Tombstones the run appended.</param>
/// <param name="Complete">True when the run is complete in the sense of <c>ErasureReport.IsComplete</c>.</param>
public sealed record DsrErasureSummary(string KeyOutcome, int ParticipantsRemoved, int ParticipantsFailed, int TombstonesAppended, bool Complete);

/// <summary>
/// One data-subject request (doc 48 section 12): who, what, when received, when due, where it stands and where the result is.
/// Holds ids, codes and counts only. A person's name or any field value never goes in it.
/// </summary>
/// <param name="Id">The request id.</param>
/// <param name="PersonId">The person the request is about.</param>
/// <param name="Kind">What was asked for.</param>
/// <param name="ReceivedAt">When the request was received.</param>
/// <param name="DueAt">When it is due: <see cref="ReceivedAt"/> plus <c>compliance.dsr.due_days</c> at the time of receipt.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="RequestedBy">The actor that filed it (a principal id).</param>
/// <param name="ResultRef">Where the result is, as an opaque reference (for example an export id). Null until completed.</param>
/// <param name="Outcome">A short reason or outcome code, for example <c>approval_required</c> or <c>held_queued</c>. Null before any run.</param>
/// <param name="Erasure">The erasure summary of a deletion that ran. Null otherwise.</param>
/// <param name="ClosedAt">When it reached <see cref="DsrStatus.Completed"/> or <see cref="DsrStatus.Refused"/>.</param>
public sealed record DataSubjectRequest(
    Guid Id,
    Guid PersonId,
    DsrKind Kind,
    DateTimeOffset ReceivedAt,
    DateTimeOffset DueAt,
    DsrStatus Status,
    string RequestedBy,
    string? ResultRef = null,
    string? Outcome = null,
    DsrErasureSummary? Erasure = null,
    DateTimeOffset? ClosedAt = null)
{
    /// <summary>True when the request is still open or in progress and <paramref name="now"/> is past the due date.</summary>
    public bool IsOverdue(DateTimeOffset now) => (Status is DsrStatus.Open or DsrStatus.InProgress) && now > DueAt;
}
