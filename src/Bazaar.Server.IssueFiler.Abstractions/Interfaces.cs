using Cdax.Core;

namespace Bazaar.Server.IssueFiler;

/// <summary>A module that observes problems. Pull: the host calls <see cref="PollAsync"/> on a schedule.</summary>
public interface IIssueSignalSource
{
    /// <summary>Component id of the source.</summary>
    string SourceId { get; }

    /// <summary>The signal kind this source produces.</summary>
    string SignalKind { get; }

    /// <summary>Returns signals observed since <paramref name="since"/>.</summary>
    /// <param name="since">Lower bound of the observation time (UTC).</param>
    /// <param name="ct">Cancellation.</param>
    IAsyncEnumerable<IssueSignal> PollAsync(DateTimeOffset since, CancellationToken ct);
}

/// <summary>The door into the pipeline for sources that push.</summary>
public interface IIssueSignalIntake
{
    /// <summary>Submits a signal. Idempotent per (fingerprint, observation time, source). Never throws for a refused signal; it returns the decision.</summary>
    /// <param name="signal">The signal.</param>
    /// <param name="submittedBy">Who submitted the signal.</param>
    /// <param name="ct">Cancellation.</param>
    ValueTask<IntakeResult> SubmitAsync(IssueSignal signal, Principal submittedBy, CancellationToken ct);
}

/// <summary>A destination. It knows nothing about consent, rate limits or dedupe; the core has done those (doc 70 section 6.1).</summary>
public interface IIssueSink
{
    /// <summary>Component id, for example <c>issue-filer-sink-github</c>.</summary>
    string SinkId { get; }

    /// <summary>What this sink can do.</summary>
    IssueSinkCapabilities Capabilities { get; }

    /// <summary>Creates an issue.</summary>
    ValueTask<SinkResult> CreateAsync(SinkTarget target, RenderedIssue issue, CancellationToken ct);

    /// <summary>Adds a comment.</summary>
    ValueTask<SinkResult> CommentAsync(SinkRef issue, string body, CancellationToken ct);

    /// <summary>Reopens an issue with a comment.</summary>
    ValueTask<SinkResult> ReopenAsync(SinkRef issue, string comment, CancellationToken ct);

    /// <summary>Closes an issue.</summary>
    ValueTask<SinkResult> CloseAsync(SinkRef issue, CloseReason reason, string? comment, CancellationToken ct);

    /// <summary>Finds an existing issue by its hidden marker. Null when none.</summary>
    ValueTask<SinkRef?> FindByMarkerAsync(SinkTarget target, string marker, CancellationToken ct);

    /// <summary>Reads live state. Never cached into the ledger as truth.</summary>
    ValueTask<SinkIssueState> ReadStateAsync(SinkRef issue, CancellationToken ct);
}

/// <summary>Pure. The same input gives the same output. Versioned so a change is visible in the ledger.</summary>
public interface IIssueTemplate
{
    /// <summary>The signal kind this template renders.</summary>
    string SignalKind { get; }

    /// <summary>Version string recorded in the ledger.</summary>
    string TemplateVersion { get; }

    /// <summary>The fact keys the template may print. The redaction gate drops every other key and counts it (doc 70 section 7).</summary>
    IReadOnlySet<string> DeclaredFactKeys { get; }

    /// <summary>Renders the issue for <paramref name="signal"/>.</summary>
    /// <param name="signal">The (already redacted) signal.</param>
    /// <param name="group">The group's state.</param>
    /// <param name="filedBy">Name of the filing install, printed in the body.</param>
    RenderedIssue Render(IssueSignal signal, GroupSummary group, string filedBy);
}

/// <summary>Read-only ledger access for the pane, Kodo and tests (doc 70 section 6.2).</summary>
public interface IIssueLedgerReader
{
    /// <summary>Reads ledger rows in sequence order.</summary>
    IAsyncEnumerable<LedgerEntry> ReadAsync(LedgerQuery query, CancellationToken ct);

    /// <summary>Re-checks the stored digest of row <paramref name="seq"/>.</summary>
    ValueTask<LedgerProof> ProveAsync(long seq, CancellationToken ct);
}
