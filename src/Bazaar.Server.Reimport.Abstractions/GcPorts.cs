using Cdax.Core;

namespace Bazaar.Server.Reimport;

/// <summary>What the GC target needs to know about one message (doc 76 section 11).</summary>
/// <param name="Body">The current body text.</param>
/// <param name="ImportOrigin">The message was written by an import (<c>source: import</c>). Only these are re-importable.</param>
/// <param name="EditedSinceImport">Somebody edited it after the import, so ours differs from the imported base.</param>
/// <param name="Tombstoned">An erasure tombstone: read-only, never restored by a re-import.</param>
public sealed record GcMessageState(string Body, bool ImportOrigin, bool EditedSinceImport, bool Tombstoned);

/// <summary>Reads GC messages for the re-import target. Read only.</summary>
public interface IGcImportedMessageReader
{
    /// <summary>The state of the message, or null when it does not exist.</summary>
    ValueTask<GcMessageState?> ReadAsync(string messageId, CancellationToken ct);
}

/// <summary>
/// The only GC writes a re-import may make. Every method adds; none edits a stored row, and there is no update, delete, replace or
/// overwrite here by design (doc 76 section 11 rule 1). A host adapts the GC log writer to this port.
/// </summary>
public interface IGcAppendOnlyWriter
{
    /// <summary>Appends a new message version carrying the "edited" marker; the old body stays stored. Only for an import-origin message nobody edited.</summary>
    ValueTask<string> AppendEditedVersionAsync(string messageId, string newBody, Principal actor, ReimportAttribution attribution, CancellationToken ct);

    /// <summary>Appends a new import-origin message with the incoming body.</summary>
    ValueTask<string> AppendImportMessageAsync(string messageId, string body, Principal actor, ReimportAttribution attribution, CancellationToken ct);

    /// <summary>Appends a <c>system</c> note naming the source, session and difference.</summary>
    ValueTask<string> AppendSystemNoteAsync(string messageId, string note, Principal actor, ReimportAttribution attribution, CancellationToken ct);
}
