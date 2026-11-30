using Cdax.Core;

namespace Bazaar.Server.IssueFiler;

/// <summary>Status of a non-crash group (doc 70 section 6.5).</summary>
public enum IssueGroupStatus
{
    /// <summary>Open.</summary>
    Open,

    /// <summary>A new issue was due but a limit deferred it.</summary>
    FilingDeferred,

    /// <summary>Resolved in a later version.</summary>
    ResolvedIn,

    /// <summary>Ignored by a person.</summary>
    Ignored,
}

/// <summary>A group of occurrences of one underlying problem (non-crash signals).</summary>
public sealed record IssueGroup(
    string Fingerprint,
    string SignalKind,
    SignalScope Scope,
    long OccurrenceCount,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    string? FirstSeenVersion,
    string? LastSeenVersion,
    DateOnly? LastCommentDate,
    IssueGroupStatus Status);

/// <summary>Where a group is filed, per sink.</summary>
public sealed record IssueRef(
    string Fingerprint,
    string SinkId,
    string Destination,
    string ExternalId,
    string? Url,
    bool Closed,
    string? FixedInVersion,
    DateTimeOffset LastSyncedAt);

/// <summary>Why an item is waiting.</summary>
public static class HoldReasons
{
    /// <summary>Mode is ask: a person decides.</summary>
    public const string ConsentAsk = "consent_ask";

    /// <summary>The residual scan found something.</summary>
    public const string ResidualScan = "residual_scan";

    /// <summary>No sink is configured.</summary>
    public const string NoSink = "no_sink";

    /// <summary>A rate cap deferred it.</summary>
    public const string RateCap = "rate_cap";

    /// <summary>The sink failed for good or its breaker is open.</summary>
    public const string SinkFailed = "sink_failed";
}

/// <summary>The decision on a hold.</summary>
public enum HoldDecision
{
    /// <summary>Released for filing.</summary>
    Approved,

    /// <summary>Refused.</summary>
    Rejected,

    /// <summary>Expired unanswered.</summary>
    Expired,
}

/// <summary>An item waiting for a person or a retry. The body is already redacted and is deleted when decided or expired.</summary>
public sealed record IssueHold(
    Guid HoldId,
    string Fingerprint,
    string Reason,
    string RenderedTitle,
    string RenderedBody,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    Principal? DecidedBy,
    HoldDecision? Decision);

/// <summary>How a signal kind is handled for a scope and sink.</summary>
public enum ConsentMode
{
    /// <summary>Nothing leaves.</summary>
    Off,

    /// <summary>A draft waits for a person.</summary>
    Ask,

    /// <summary>Filed without asking.</summary>
    Auto,
}

/// <summary>The current consent for one scope, signal kind and sink.</summary>
public sealed record IssueConsent(SignalScope Scope, string SignalKind, string SinkId, ConsentMode Mode, Principal SetBy, DateTimeOffset SetAt);
