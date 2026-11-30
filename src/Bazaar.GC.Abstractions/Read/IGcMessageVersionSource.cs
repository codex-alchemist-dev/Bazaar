using Bazaar.Server.Gc.Model;

namespace Bazaar.Server.Gc.Read;

/// <summary>
/// Loads every stored version of one message with its text opened, for the history route and the "edited" view
/// (docs/design/01 Edits: every version stays readable). It reads; it does not authorise. The caller has checked the viewer's grant.
/// </summary>
public interface IGcMessageVersionSource
{
    /// <summary>
    /// All versions of the message in any order, or an empty list when the GC or the message does not exist. A version whose
    /// author was erased carries <see cref="Body.GcBodyText.ErasedText"/>; a tombstone carries an empty body.
    /// </summary>
    Task<IReadOnlyList<MessageVersionRecord>> ListVersionsAsync(Guid gcId, Guid messageId, CancellationToken ct);
}
