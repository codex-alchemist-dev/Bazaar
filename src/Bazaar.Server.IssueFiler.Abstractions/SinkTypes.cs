namespace Bazaar.Server.IssueFiler;

/// <summary>The operations a sink supports.</summary>
[Flags]
public enum IssueSinkCapabilities
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Create an issue.</summary>
    Create = 1,

    /// <summary>Comment on an issue.</summary>
    Comment = 2,

    /// <summary>Close an issue.</summary>
    Close = 4,

    /// <summary>Reopen an issue.</summary>
    Reopen = 8,

    /// <summary>Find an issue by marker.</summary>
    FindByMarker = 16,

    /// <summary>Read live issue state.</summary>
    ReadState = 32,
}

/// <summary>Why an issue is closed.</summary>
public enum CloseReason
{
    /// <summary>A fix shipped.</summary>
    Fixed,

    /// <summary>Not a real problem.</summary>
    NotAProblem,

    /// <summary>Duplicate of another.</summary>
    Duplicate,

    /// <summary>Closed for another reason.</summary>
    Other,
}

/// <summary>Where a sink should put an issue. GitHub: <c>owner/name</c>; email: an address id; GC: a GC id.</summary>
/// <param name="SinkId">The sink's id.</param>
/// <param name="Destination">The destination inside the sink.</param>
public sealed record SinkTarget(string SinkId, string Destination);

/// <summary>A reference to an issue held by a sink.</summary>
/// <param name="SinkId">The sink's id.</param>
/// <param name="Destination">The destination inside the sink.</param>
/// <param name="ExternalId">Issue number, message id or GC message id.</param>
/// <param name="Url">A link, when the sink has one.</param>
public sealed record SinkRef(string SinkId, string Destination, string ExternalId, string? Url);

/// <summary>A sink failure. Expected failures are data, never exceptions.</summary>
/// <param name="Code">Machine code.</param>
/// <param name="Message">Short text, free of secrets.</param>
/// <param name="Retryable">Whether trying again can help.</param>
/// <param name="RetryAfter">The earliest retry delay the sink asked for.</param>
public sealed record SinkFailure(string Code, string Message, bool Retryable, TimeSpan? RetryAfter);

/// <summary>The result of one sink call.</summary>
/// <param name="Ok">True on success.</param>
/// <param name="Ref">The issue reference on success, when there is one.</param>
/// <param name="Failure">The failure when <paramref name="Ok"/> is false.</param>
public sealed record SinkResult(bool Ok, SinkRef? Ref, SinkFailure? Failure)
{
    /// <summary>A success result.</summary>
    public static SinkResult Success(SinkRef? reference = null) => new(true, reference, null);

    /// <summary>A failure result.</summary>
    public static SinkResult Fail(SinkFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new SinkResult(false, null, failure);
    }
}

/// <summary>An issue ready for a sink. Title and body have passed the redaction gate.</summary>
/// <param name="Title">At most 120 characters.</param>
/// <param name="Body">The body, including the hidden marker.</param>
/// <param name="Marker">The hidden marker text, for dedupe.</param>
/// <param name="Labels">Labels to apply.</param>
public sealed record RenderedIssue(string Title, string Body, string Marker, IReadOnlyList<string> Labels);

/// <summary>Live issue state read from a sink.</summary>
/// <param name="Open">True when open.</param>
/// <param name="Deleted">True when the issue no longer exists.</param>
/// <param name="LinkedFixes">Linked fix references, such as pull request numbers.</param>
/// <param name="CheckedAt">When the state was read (UTC).</param>
public sealed record SinkIssueState(bool Open, bool Deleted, IReadOnlyList<string> LinkedFixes, DateTimeOffset CheckedAt);
