using Bazaar.Server.Gc.Model;

namespace Bazaar.Server.Gc.Edit;

/// <summary>What an edit needs to know about the message as it stands: the header, the original author and time, and the current version.</summary>
/// <param name="Gc">The GC header, for the archive check.</param>
/// <param name="AuthorId">Who wrote the original message.</param>
/// <param name="CreatedAt">When the original message was written (the edit window is measured from here).</param>
/// <param name="Version">Highest stored version number.</param>
/// <param name="VersionSeq">Seq of the event that created that version.</param>
/// <param name="BodyCiphertext">The sealed body of that version.</param>
/// <param name="KeyId">The key that version is sealed under.</param>
/// <param name="Nonce">The cipher nonce of that version, or empty.</param>
/// <param name="FirstSeq">Seq of the message's first event (its <c>n</c>), or 0 when the source does not know it.</param>
public sealed record GcEditSnapshot(
    GcRecord Gc,
    Guid AuthorId,
    DateTimeOffset CreatedAt,
    int Version,
    long VersionSeq,
    ReadOnlyMemory<byte> BodyCiphertext,
    Guid KeyId,
    ReadOnlyMemory<byte> Nonce,
    long FirstSeq = 0);

/// <summary>Reads the state an edit is planned against (docs/design/01, Edits). Read only; the writer does the append.</summary>
public interface IGcEditSource
{
    /// <summary>The current state of one message, or null when the GC or message does not exist.</summary>
    Task<GcEditSnapshot?> LoadAsync(Guid gcId, Guid messageId, CancellationToken ct);

    /// <summary>
    /// The edit already written under this idempotency key (editor and request id), or null. A retry after a lost answer (a crash
    /// between commit and reply) must get the original result; planning it again would compare the text with itself and refuse it.
    /// </summary>
    Task<(long Seq, int Version)?> FindPriorEditAsync(Guid gcId, Guid messageId, Guid editorId, string clientMsgId, CancellationToken ct);
}
