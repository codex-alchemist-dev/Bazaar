namespace Bazaar.Server.Gc.Edit;

/// <summary>
/// A port through which software that has already acted on a GC message says so (docs/design/01, Edits). The edit path asks every
/// registered source; when any answers yes, the edit also appends the "source edited after use" system note and does not re-fire
/// reactions. Each module that acts on messages (agent wakes, triggers) contributes its own source. With none registered, no
/// message counts as acted on and no note is written.
/// </summary>
public interface IGcMessageUseSource
{
    /// <summary>True when this module's software has already acted on the message (<paramref name="firstSeq"/> is its first event).</summary>
    Task<bool> WasActedOnAsync(Guid gcId, Guid messageId, long firstSeq, CancellationToken ct);
}
