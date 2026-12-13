using Bazaar.Contracts.Wire;

namespace Bazaar.Server.Gc.Refs;

/// <summary>
/// [PROPOSED, docs/design/01 "References in one transaction, snapshot resolvers and read side"] Makes the frozen snapshot of one attachment
/// kind for a person's <c>gc.send</c>. A module that owns the kind registers one (the board for <c>task</c>, the blob store for <c>blob</c>),
/// so the GC module never references a feature module. One resolver per kind; the first registered wins.
/// </summary>
public interface IEntryRefSnapshotResolver
{
    /// <summary>The <c>entry_ref</c> kind this resolver answers for.</summary>
    string Kind { get; }

    /// <summary>
    /// The snapshot of <paramref name="id"/> as a JSON object, or null when the target does not exist or <paramref name="posterId"/> may not
    /// see it (the send is then refused and nothing is written). <paramref name="mediaTypeHint"/> is the client's hint and is never trusted.
    /// </summary>
    ValueTask<string?> ResolveAsync(string id, Guid posterId, string? mediaTypeHint, CancellationToken ct);

    /// <summary>
    /// As <see cref="ResolveAsync(string, Guid, string?, CancellationToken)"/>, also given the client's display-name hint (a file name). The default
    /// ignores the name, so an existing resolver is unchanged; a resolver that keeps a name treats it as untrusted text.
    /// </summary>
    ValueTask<string?> ResolveAsync(string id, Guid posterId, string? mediaTypeHint, string? nameHint, CancellationToken ct) =>
        ResolveAsync(id, posterId, mediaTypeHint, ct);
}

/// <summary>
/// [PROPOSED] Where the GC reads learn the attachments of a page of messages (doc 02, "Message references on the wire"): one query per page.
/// A missing implementation leaves <see cref="WireGcMessage.Refs"/> null.
/// </summary>
public interface IGcMessageRefSource
{
    /// <summary>The references of each given message, keyed by the message's first seq (<c>n</c>), ordered by <c>(kind, id)</c>. Messages with none are left out.</summary>
    ValueTask<IReadOnlyDictionary<long, IReadOnlyList<WireEntryRef>>> GetRefsAsync(Guid gcId, IReadOnlyCollection<long> seqs, CancellationToken ct);
}
