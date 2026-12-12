using System.Collections;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Chat;

/// <summary>
/// Who is in the group chat, as the last <c>gc.members</c> answer said (docs/design/01 "Mentions", docs/design/02 "GC members").
/// It is the dictionary a <see cref="ChatTimeline"/> labels authors from and the list a mention is resolved against. Thread-safe;
/// <see cref="Replace"/> swaps the whole set, so a member who left disappears. Members the server gave no name are kept out: a
/// person cannot type a name that does not exist.
/// </summary>
public sealed class ChatRosterDictionary : IReadOnlyDictionary<Guid, ChatMember>
{
    private readonly Lock _gate = new();
    private Dictionary<Guid, ChatMember> _byId = [];

    /// <summary>Replaces the roster with the members of an answer.</summary>
    public void Replace(IEnumerable<GcMemberItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var next = new Dictionary<Guid, ChatMember>();
        foreach (GcMemberItem item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Name)) continue;
            next[item.PrincipalId] = new ChatMember(item.Name.Trim(), string.Equals(item.Kind, "agent", StringComparison.OrdinalIgnoreCase));
        }

        lock (_gate) _byId = next;
    }

    /// <summary>The members, ordered by name then id, for a stable pick order.</summary>
    public IReadOnlyList<KeyValuePair<Guid, ChatMember>> Members()
    {
        lock (_gate) return [.. _byId.OrderBy(p => p.Value.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Key)];
    }

    /// <inheritdoc />
    public int Count
    {
        get { lock (_gate) return _byId.Count; }
    }

    /// <inheritdoc />
    public IEnumerable<Guid> Keys => Members().Select(p => p.Key);

    /// <inheritdoc />
    public IEnumerable<ChatMember> Values => Members().Select(p => p.Value);

    /// <inheritdoc />
    public ChatMember this[Guid key]
    {
        get { lock (_gate) return _byId[key]; }
    }

    /// <inheritdoc />
    public bool ContainsKey(Guid key)
    {
        lock (_gate) return _byId.ContainsKey(key);
    }

    /// <inheritdoc />
    public bool TryGetValue(Guid key, out ChatMember value)
    {
        lock (_gate) return _byId.TryGetValue(key, out value!);
    }

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<Guid, ChatMember>> GetEnumerator() => Members().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
