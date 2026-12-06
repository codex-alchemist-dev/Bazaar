namespace Bazaar.Contracts.IssueFiler;

/// <summary>
/// The Issue Filer hold routes the client and the server share (docs/design/70 section 12, Holds view; sections 6.3 step 4 and 9.1).
/// Paths are rooted. Every route answers an <see cref="IssueFilerReplyDto"/> body, also on a refusal, so an error is data and never a bare status.
/// None of the decide routes reads a request body: the decider is always the signed-in caller.
/// </summary>
public static class IssueFilerRoutes
{
    /// <summary>The route root.</summary>
    public const string Root = "/api/issuefiler/v1";

    /// <summary><c>GET</c>: the holds that still wait for a decision (<see cref="IssueFilerReplyDto.Holds"/>). Listing never approves anything.</summary>
    public const string Holds = Root + "/holds";

    /// <summary><c>POST</c> template: approve one hold, which files its stored redacted draft.</summary>
    public const string ApproveTemplate = Root + "/holds/{holdId:guid}/approve";

    /// <summary><c>POST</c> template: reject one hold. Nothing is sent.</summary>
    public const string RejectTemplate = Root + "/holds/{holdId:guid}/reject";

    /// <summary>The approve path of one hold.</summary>
    public static string Approve(Guid holdId) => $"{Root}/holds/{holdId:D}/approve";

    /// <summary>The reject path of one hold.</summary>
    public static string Reject(Guid holdId) => $"{Root}/holds/{holdId:D}/reject";
}

/// <summary>The outcome names a reply carries (<see cref="IssueFilerReplyDto.Outcome"/>).</summary>
public static class IssueFilerOutcomes
{
    /// <summary>A listing worked.</summary>
    public const string Ok = "ok";

    /// <summary>The hold was approved and its issue filed.</summary>
    public const string Filed = "filed";

    /// <summary>The hold was approved and an issue with the same marker already existed, so it was adopted.</summary>
    public const string Adopted = "adopted";

    /// <summary>The hold was rejected. Nothing was sent.</summary>
    public const string Rejected = "rejected";

    /// <summary>The caller may not do this (an agent, or anyone but a person).</summary>
    public const string Denied = "denied";

    /// <summary>No such hold, or it was already decided or expired.</summary>
    public const string NotFound = "not_found";

    /// <summary>A rate cap stopped the filing. The hold stays pending.</summary>
    public const string Deferred = "deferred";

    /// <summary>The sink failed, filing is off, or the text no longer passes the gate. The hold stays pending.</summary>
    public const string Failed = "failed";

    /// <summary>The module or a store is not available.</summary>
    public const string Unavailable = "unavailable";
}

/// <summary>
/// One hold with the exact redacted draft the owner would approve. Nothing unredacted is ever carried: <see cref="Title"/> and
/// <see cref="Body"/> are the stored, already redacted text. <see cref="Reason"/> is why it waits (consent_ask, residual_scan, rate_cap and so on).
/// </summary>
public sealed record IssueHoldDto(
    Guid HoldId,
    string Title,
    string Body,
    IReadOnlyList<string> Labels,
    string SignalKind,
    string ScopeKind,
    string ScopeId,
    string Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>The body of every Issue Filer reply. <see cref="Holds"/> is set on a listing only.</summary>
public sealed record IssueFilerReplyDto(string Outcome, IReadOnlyList<IssueHoldDto>? Holds = null, string? Detail = null);
