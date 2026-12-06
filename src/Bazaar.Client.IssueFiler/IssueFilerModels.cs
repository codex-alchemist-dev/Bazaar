namespace Bazaar.Client.IssueFiler;

/// <summary>
/// One hold with the exact redacted draft a person would approve (docs/design/70 section 12). The text is what the server stored and
/// will file; the client shows it unchanged and never edits it.
/// </summary>
public sealed record HoldInfo(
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

/// <summary>What a call came to. Each value is shown as words; none is hidden.</summary>
public enum IssueFilerOutcome
{
    /// <summary>A listing worked.</summary>
    Ok,

    /// <summary>Approved and the issue was filed.</summary>
    Filed,

    /// <summary>Approved and an issue with the same marker already existed, so it was adopted.</summary>
    Adopted,

    /// <summary>Rejected. Nothing was sent.</summary>
    Rejected,

    /// <summary>The caller may not do this.</summary>
    Denied,

    /// <summary>No such hold, or it was already decided or expired. On the list route a 404 means the module is not installed.</summary>
    NotFound,

    /// <summary>A rate cap stopped the filing. The hold stays pending.</summary>
    Deferred,

    /// <summary>The sink failed, filing is off, or the text no longer passes the gate. The hold stays pending.</summary>
    Failed,

    /// <summary>The module, a store or the server could not be reached.</summary>
    Unavailable,
}

/// <summary>The result of one call. <see cref="Holds"/> is set on a listing only; <see cref="Detail"/> is the server's note, if any.</summary>
public sealed record IssueFilerResult(IssueFilerOutcome Outcome, IReadOnlyList<HoldInfo>? Holds = null, string? Detail = null);
