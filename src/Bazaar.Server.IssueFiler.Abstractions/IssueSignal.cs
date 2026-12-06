namespace Bazaar.Server.IssueFiler;

/// <summary>How serious a signal is. Ordered, so a policy can compare.</summary>
public enum Severity
{
    /// <summary>For the record.</summary>
    Info,

    /// <summary>Worth a look.</summary>
    Warning,

    /// <summary>Something failed.</summary>
    Error,

    /// <summary>Needs attention now.</summary>
    Critical,
}

/// <summary>Who a signal is about: <c>install</c>, <c>tenant</c> (reserved) or <c>user</c>. Agents are never a scope (doc 70 section 6.4).</summary>
/// <param name="Kind">The scope kind.</param>
/// <param name="Id">The scope id.</param>
public readonly record struct SignalScope(string Kind, string Id);

/// <summary>
/// One raw observation from a source (doc 70 section 6.1). Sources never decide whether to file. <paramref name="Facts"/> holds scalar
/// values only; each passes the redactor before a template can print it.
/// </summary>
/// <param name="SignalKind">For example <c>crash</c>, <c>kodo.incident</c>, <c>module.silent</c>, <c>dependency.finding</c>, <c>agent.loop_guard</c>.</param>
/// <param name="SourceId">Component id of the source module.</param>
/// <param name="Fingerprint">Opaque and stable per underlying problem, never per occurrence.</param>
/// <param name="Scope">Who the signal is about.</param>
/// <param name="Severity">How serious it is.</param>
/// <param name="Summary">Short plain text, not yet redacted.</param>
/// <param name="Facts">Scalar facts only.</param>
/// <param name="Version">Product or module SemVer, when relevant.</param>
/// <param name="ObservedAt">When the source saw it (UTC).</param>
public sealed record IssueSignal(
    string SignalKind,
    string SourceId,
    string Fingerprint,
    SignalScope Scope,
    Severity Severity,
    string Summary,
    IReadOnlyDictionary<string, string> Facts,
    string? Version,
    DateTimeOffset ObservedAt);

/// <summary>What intake did with a submitted signal.</summary>
public enum IntakeOutcome
{
    /// <summary>Accepted into the pipeline.</summary>
    Accepted,

    /// <summary>The same fingerprint, source and observation time arrived before.</summary>
    Duplicate,

    /// <summary>Refused: bad shape or too large.</summary>
    Refused,
}

/// <summary>The decision returned by <see cref="IIssueSignalIntake.SubmitAsync"/>.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="ReasonCode">A machine code when the signal was refused or held, otherwise null.</param>
public sealed record IntakeResult(IntakeOutcome Outcome, string? ReasonCode = null);

/// <summary>A group's running state, handed to templates (doc 70 section 6.3).</summary>
/// <param name="OccurrenceCount">How many times the problem was seen.</param>
/// <param name="FirstSeenAt">First observation (UTC).</param>
/// <param name="LastSeenAt">Latest observation (UTC).</param>
/// <param name="FirstSeenVersion">Version at first sight, if any.</param>
/// <param name="LastSeenVersion">Version at latest sight, if any.</param>
public sealed record GroupSummary(
    long OccurrenceCount,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    string? FirstSeenVersion,
    string? LastSeenVersion);
