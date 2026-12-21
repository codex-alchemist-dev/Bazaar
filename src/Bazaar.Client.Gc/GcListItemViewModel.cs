using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc;

/// <summary>
/// One row of the GC list (<c>gc.list</c>, docs/design/02, GC list; docs/design/27-client-architecture.md, GC pane). A direct message is a
/// two-member GC, so its kind badge reads <c>DM</c>; every other kind reads <c>group</c>. Immutable and built without I/O.
/// <para>
/// The rail (doc 100 section 4) also shows the DM peer's avatar, the last message, pins, mentions and an agent's state. <c>gc.list</c>
/// does not carry them, so <see cref="From"/> leaves them empty and the row falls back to what the server sent; a source that knows
/// them sets the init-only properties. The peer comes from <c>gc.members</c> (<see cref="GcRailPeers"/>); the wire carries none of the
/// others yet.
/// </para>
/// </summary>
/// <param name="GcId">The group chat to open.</param>
/// <param name="Title">The stored title, or a plain label when the GC has none.</param>
/// <param name="Kind">The GC's type key as the server sends it.</param>
/// <param name="IsDirectMessage">True for a DM.</param>
/// <param name="KindBadge">Text of the kind badge: <c>DM</c> or <c>group</c>.</param>
/// <param name="MemberCount">Active members.</param>
/// <param name="UnreadCount">Entries past the last-read cursor, or null when this client holds no cursor for the GC (the count is unknown, not zero).</param>
/// <param name="LastActivity">When the GC's last entry was written, or null for a GC with none.</param>
/// <param name="IsDefault">True for the GC the server says to open by default.</param>
public sealed record GcListItemViewModel(
    Guid GcId,
    string Title,
    string Kind,
    bool IsDirectMessage,
    string KindBadge,
    int MemberCount,
    int? UnreadCount,
    DateTimeOffset? LastActivity,
    bool IsDefault)
{
    /// <summary>The other member of a DM, for the avatar; null for a group or when unknown.</summary>
    public GcRailMember? Peer { get; init; }

    /// <summary>The chat's last message, for the preview line; null when unknown.</summary>
    public GcLastMessage? LastMessage { get; init; }

    /// <summary>True when the person pinned the chat to the top of the rail.</summary>
    public bool IsPinned { get; init; }

    /// <summary>Unread messages that mention the person; 0 when none or unknown.</summary>
    public int MentionCount { get; init; }

    /// <summary>The state of the chat's agent (a DM's agent peer), or null when it has none or it is unknown.</summary>
    public GcAgentState? AgentState { get; init; }

    /// <summary>The type key of a direct message GC (two members), as the server stores it.</summary>
    public const string DirectMessageKind = "dm";

    /// <summary>Maps one row of a <c>gc.list</c> answer.</summary>
    /// <param name="item">The server's row.</param>
    /// <param name="defaultGcId">The GC the server says to open by default, or null.</param>
    /// <param name="lastRead">The last sequence number this client applied for the GC (its replay cursor), or null when it holds none.</param>
    public static GcListItemViewModel From(GcListItem item, Guid? defaultGcId, long? lastRead)
    {
        ArgumentNullException.ThrowIfNull(item);

        var isDm = string.Equals(item.Kind, DirectMessageKind, StringComparison.Ordinal);
        var title = string.IsNullOrWhiteSpace(item.Title) ? (isDm ? "Direct message" : "Untitled group chat") : item.Title;
        int? unread = lastRead is { } read
            ? (int)Math.Min(int.MaxValue, Math.Max(0L, item.HeadSeq - read))
            : null;
        return new GcListItemViewModel(
            item.GcId,
            title,
            item.Kind,
            isDm,
            isDm ? "DM" : "group",
            item.MemberCount,
            unread,
            item.LastActivityTs,
            defaultGcId == item.GcId);
    }
}
