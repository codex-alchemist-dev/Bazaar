namespace Bazaar.Client.Chat.Abstractions;

/// <summary>
/// One attachment of a message or of a draft (docs/design/27, GC message pipeline items 6 and 7; docs/design/01 "Attachments"): an
/// <c>entry_ref</c> kind, the target's id and, for a posted message, the snapshot frozen at post. The chat module only carries it; the
/// optional attachments module decides how it looks.
/// </summary>
/// <param name="Kind">One of <c>pr</c>, <c>task</c>, <c>vault_doc</c>, <c>gc</c>, <c>blob</c>, <c>decision</c>, or a kind this client does not know.</param>
/// <param name="Id">The target's id within its kind.</param>
/// <param name="Snapshot">The frozen snapshot as JSON object text; <c>{}</c> for a draft attachment or when nothing was frozen.</param>
public sealed record ChatAttachment(string Kind, string Id, string Snapshot = "{}")
{
    /// <summary>For a draft: the label the attach step showed (a card title, a file name). Never sent; used to name the attachment when the draft has no text.</summary>
    public string? Label { get; init; }

    /// <summary>For a draft blob: the media type hint to send with it. The server never trusts it.</summary>
    public string? MediaType { get; init; }
}

/// <summary>The attachments of a line, compared by value so a rebuilt line with the same references is not seen as changed.</summary>
public sealed class ChatAttachmentList(IReadOnlyList<ChatAttachment> items) : IReadOnlyList<ChatAttachment>, IEquatable<ChatAttachmentList>
{
    private readonly IReadOnlyList<ChatAttachment> _items = items ?? throw new ArgumentNullException(nameof(items));

    /// <summary>An empty list.</summary>
    public static ChatAttachmentList Empty { get; } = new([]);

    /// <inheritdoc />
    public int Count => _items.Count;

    /// <inheritdoc />
    public ChatAttachment this[int index] => _items[index];

    /// <inheritdoc />
    public bool Equals(ChatAttachmentList? other) => other is not null && _items.SequenceEqual(other._items);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ChatAttachmentList);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (ChatAttachment item in _items) hash.Add(item);
        return hash.ToHashCode();
    }

    /// <inheritdoc />
    public IEnumerator<ChatAttachment> GetEnumerator() => _items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
