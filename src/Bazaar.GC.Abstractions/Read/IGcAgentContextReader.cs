using Bazaar.Contracts.Wire;

namespace Bazaar.Server.Gc.Read;

/// <summary>
/// The GC reads an agent's context builder uses (doc 01, "Provenance and trust": context builders never deliver quarantined events).
/// Same shapes as <c>IGcStreamSource.ReadAsync</c> and <c>ReadTailAsync</c>, but a quarantined message is never returned, in any
/// version. The original stays in the log and in the viewer-facing reads, for audit. The caller has already checked the grant.
/// </summary>
public interface IGcAgentContextReader
{
    /// <summary>Messages after the cursors, ascending by <c>Ev</c>, without quarantined ones.</summary>
    ValueTask<IReadOnlyList<WireGcMessage>> ReadAsync(
        Guid gcId, long after, long editAfter, long afterEv, int limit, CancellationToken ct);

    /// <summary>The last <paramref name="limit"/> non-quarantined messages, oldest first, as current versions.</summary>
    ValueTask<IReadOnlyList<WireGcMessage>> ReadTailAsync(Guid gcId, int limit, CancellationToken ct);
}
