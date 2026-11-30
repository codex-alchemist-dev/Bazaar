using Cdax.Core;

namespace Bazaar.Server.Narrative;

/// <summary>
/// The pointers from a narrative line to the evidence behind it (doc 76 section 8.3): a GC sequence number, an audit sequence number,
/// a Vault commit and a re-import session. A line without links is allowed. A link is a reference, never a copy.
/// </summary>
public sealed record NarrativeLinks(long? GcSeq = null, long? AuditSeq = null, string? CommitSha = null, Guid? ReimportSession = null)
{
    /// <summary>No links.</summary>
    public static NarrativeLinks None { get; } = new();
}

/// <summary>
/// One line of the displayable "why did this change" story (doc 76 section 8.3). It is not evidence: the audit log is. Detail holds
/// short structured facts; the summary is a readable sentence from a deterministic template.
/// </summary>
public sealed record NarrativeEvent(
    Guid EventId,
    string SubjectKind,
    string SubjectId,
    string Stage,
    string Summary,
    IReadOnlyDictionary<string, string> Detail,
    Principal TriggeredBy,
    DateTimeOffset OccurredAt,
    NarrativeLinks Links);

/// <summary>What a summarizer is given: the structured facts of one stage of one subject.</summary>
public sealed record NarrativeContext(
    string SubjectKind,
    string SubjectId,
    string Stage,
    IReadOnlyDictionary<string, string> Facts,
    Principal TriggeredBy,
    DateTimeOffset OccurredAt,
    NarrativeLinks Links);

/// <summary>
/// The only narrative type other modules reference. Emitting is fire and forget: narrative loss never fails the caller (doc 76 section
/// 8.3, looser atomicity than the data track). An implementation must not throw and must not block.
/// </summary>
public interface INarrativeSink
{
    /// <summary>Hands one event over. Never throws.</summary>
    void Emit(NarrativeEvent evt);
}

/// <summary>One summarizer per stage, registered by the module that owns the stage. Pure: facts in, event out, no I/O.</summary>
public interface INarrativeSummarizer
{
    /// <summary>The stage this summarizer handles, for example <c>reimport.diffed</c>.</summary>
    string Stage { get; }

    /// <summary>Builds the event for the context. Deterministic: the same facts give the same summary.</summary>
    NarrativeEvent Summarize(NarrativeContext ctx);
}

/// <summary>Reads the story of one subject for one reader. A line the reader could not read at its source is not in the result.</summary>
public interface INarrativeReader
{
    /// <summary>The lines of a subject in time order, filtered by what <paramref name="reader"/> may see.</summary>
    IAsyncEnumerable<NarrativeEvent> ReadAsync(string subjectKind, string subjectId, Principal reader, CancellationToken ct);
}

/// <summary>
/// Decides whether a reader may see a line: true only when the reader could read the GC, task or file the line describes (doc 76 section
/// 8.4). The owning modules implement it. With no implementation nothing is readable.
/// </summary>
public interface INarrativeAccessPolicy
{
    /// <summary>True when <paramref name="reader"/> may see <paramref name="evt"/>.</summary>
    ValueTask<bool> CanReadAsync(Principal reader, NarrativeEvent evt, CancellationToken ct);
}

/// <summary>
/// Where lines are kept. The shape is the append-only rule (doc 76 section 8.4): there is no update and no delete. A correction is
/// a new event. Erasure of a subject's content is a tombstone flow owned by the erasure module (doc 48), not a method here.
/// </summary>
public interface INarrativeStore
{
    /// <summary>Appends one line.</summary>
    ValueTask AppendAsync(NarrativeEvent evt, CancellationToken ct);

    /// <summary>The lines of a subject in <see cref="NarrativeEvent.OccurredAt"/> order, then append order.</summary>
    IAsyncEnumerable<NarrativeEvent> ReadAsync(string subjectKind, string subjectId, CancellationToken ct);
}

/// <summary>The sink used when the narrative module is off: it drops every event, so emitters never need to know (doc 76 section 8.3).</summary>
public sealed class NullNarrativeSink : INarrativeSink
{
    /// <summary>The shared instance.</summary>
    public static NullNarrativeSink Instance { get; } = new();

    /// <inheritdoc />
    public void Emit(NarrativeEvent evt)
    {
        // Narrative is off; there is nowhere to put the event.
    }
}
